using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace CDML.Robos.Apoio;

/// <summary>
/// Sobe o CDML de verdade (o mesmo executável da clínica) num banco novo e numa porta livre, com a prévia ligada:
/// os dados fictícios das telas. Guarda o registro do servidor, porque erro que a tela engole aparece ali.
/// </summary>
public sealed partial class ServidorDosRobos : IAsyncDisposable
{
    private readonly Process _processo;
    private readonly StringBuilder _registro = new();
    private readonly object _trava = new();
    private int _lidoAte;

    private ServidorDosRobos(Process processo, string endereco, string arquivoDoRegistro)
    {
        _processo = processo;
        Endereco = endereco;
        ArquivoDoRegistro = arquivoDoRegistro;
    }

    public string Endereco { get; }

    public string ArquivoDoRegistro { get; }

    /// <param name="sistemaVerdadeiro">v98-2: sem a prévia (os serviços de verdade sobre o banco), com entrada de verdade e sem o
    /// segundo fator. Usado pela carga do CI e pelos robôs sobre o sistema verdadeiro.</param>
    public static async Task<ServidorDosRobos> SubirAsync(string conexao, string pastaDeSaida, bool sistemaVerdadeiro = false)
    {
        var porta = PortaLivre();
        var endereco = $"http://localhost:{porta}";
        var arquivo = Path.Combine(pastaDeSaida, "servidor.log");
        var processo = Iniciar(conexao, [], endereco, sistemaVerdadeiro);
        var servidor = new ServidorDosRobos(processo, endereco, arquivo);
        processo.OutputDataReceived += (_, e) => servidor.Anotar(e.Data);
        processo.ErrorDataReceived += (_, e) => servidor.Anotar(e.Data);
        processo.BeginOutputReadLine();
        processo.BeginErrorReadLine();

        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        var limite = DateTime.UtcNow.AddSeconds(120);
        while (DateTime.UtcNow < limite)
        {
            if (processo.HasExited)
            {
                throw new InvalidOperationException("O CDML não subiu. Registro do servidor:\n" + servidor.TodoORegistro());
            }

            try
            {
                var resposta = await http.GetAsync(endereco + "/entrar");
                if (resposta.StatusCode == HttpStatusCode.OK)
                {
                    return servidor;
                }
            }
            catch (HttpRequestException)
            {
                // ainda subindo
            }

            await Task.Delay(500);
        }

        await servidor.DisposeAsync();
        throw new TimeoutException("O CDML não respondeu em 2 minutos. Registro do servidor:\n" + servidor.TodoORegistro());
    }

    /// <summary>"acesso criar-gestor": o primeiro gestor do banco novo. Devolve a senha provisória que o comando mostra uma vez.</summary>
    public static async Task<string> CriarGestorAsync(string conexao, string nome, string email)
    {
        using var processo = Iniciar(conexao, ["acesso", "criar-gestor", "--nome", nome, "--email", email], endereco: null);
        var saida = await processo.StandardOutput.ReadToEndAsync();
        var erro = await processo.StandardError.ReadToEndAsync();
        await processo.WaitForExitAsync();
        var achado = SenhaProvisoria().Match(saida);
        return achado.Success
            ? achado.Groups[1].Value
            : throw new InvalidOperationException($"O criar-gestor não mostrou a senha provisória.\n{saida}\n{erro}");
    }

    /// <summary>
    /// v98-2: um comando de linha do CDML (semear-ficticio, criar-usuarios-de-teste…) sobre o banco dos robôs, com a saída e o erro.
    /// Lança se o comando sair com erro.
    /// </summary>
    public static async Task<string> RodarComandoAsync(string conexao, params string[] argumentos)
    {
        using var processo = Iniciar(conexao, argumentos, endereco: null, sistemaVerdadeiro: true);
        var saida = processo.StandardOutput.ReadToEndAsync();
        var erro = processo.StandardError.ReadToEndAsync();
        await processo.WaitForExitAsync();
        return processo.ExitCode == 0
            ? await saida
            : throw new InvalidOperationException($"O comando \"{string.Join(' ', argumentos.Take(1))}\" saiu com {processo.ExitCode}.\n{await saida}\n{await erro}");
    }

    /// <summary>Linhas novas do registro com falha do servidor ("fail:" ou "crit:" do ASP.NET Core) desde a última leitura.</summary>
    public IReadOnlyList<string> FalhasNovas()
    {
        string novo;
        lock (_trava)
        {
            novo = _registro.ToString(_lidoAte, _registro.Length - _lidoAte);
            _lidoAte = _registro.Length;
        }

        var linhas = novo.Split('\n');
        var falhas = new List<string>();
        for (var i = 0; i < linhas.Length; i++)
        {
            if ((linhas[i].StartsWith("fail:", StringComparison.Ordinal) || linhas[i].StartsWith("crit:", StringComparison.Ordinal))
                && !EhRuidoDeDesconexao(linhas, i) && !EhPermissaoDoVerComo(linhas, i))
            {
                // A linha seguinte traz a mensagem; o resto (a pilha) fica no servidor.log.
                var mensagem = i + 1 < linhas.Length ? linhas[i + 1].Trim() : "";
                falhas.Add($"servidor: {linhas[i].Trim()} {mensagem}".Trim());
            }
        }

        return falhas;
    }

    private int _avisosAte;

    /// <summary>
    /// Linhas novas com "warn:" desde a última leitura (cursor próprio, independente de <see cref="FalhasNovas"/>), com a mensagem da
    /// linha seguinte. Não reprova: é o que a tela engole em silêncio (ex.: uma leitura que caiu no tempo do banco e virou aviso) e
    /// explica uma tela que demorou. v101: a carga reprovou por 30 s de espera sem nenhum "fail:", e o aviso não estava no relatório.
    /// </summary>
    public IReadOnlyList<string> AvisosNovos()
    {
        string novo;
        lock (_trava)
        {
            novo = _registro.ToString(_avisosAte, _registro.Length - _avisosAte);
            _avisosAte = _registro.Length;
        }

        var linhas = novo.Split('\n');
        var avisos = new List<string>();
        for (var i = 0; i < linhas.Length; i++)
        {
            if (linhas[i].StartsWith("warn:", StringComparison.Ordinal))
            {
                avisos.Add($"{linhas[i].Trim()} {(i + 1 < linhas.Length ? linhas[i + 1].Trim() : string.Empty)}".Trim());
            }
        }

        return avisos;
    }

    /// <summary>
    /// A única falha do registro que não é defeito: o navegador já saiu da tela (o robô foi para outra, ou fechou a aba)
    /// e o servidor, ao descartar a conexão minutos depois, cancela a troca de endereço que estava pendente. Ninguém vê.
    /// Fica restrito a esse caso: cancelamento dentro do RemoteNavigationManager ou o JS já desconectado.
    /// </summary>
    private static bool EhRuidoDeDesconexao(string[] linhas, int inicio)
    {
        var trecho = string.Join('\n', linhas.Skip(inicio).Take(8));
        return trecho.Contains("Microsoft.JSInterop.JSDisconnectedException", StringComparison.Ordinal)
               || (trecho.Contains("System.Threading.Tasks.TaskCanceledException", StringComparison.Ordinal)
                   && trecho.Contains("RemoteNavigationManager", StringComparison.Ordinal));
    }

    /// <summary>
    /// Ruído da prévia, não defeito: o "ver como" troca o usuário da prévia para TODOS os circuitos, e o circuito da tela
    /// anterior (o servidor o guarda alguns minutos depois que o navegador sai) relê no relógio dele (a fila a cada 30 s) já
    /// como o perfil novo e recebe "Você não tem permissão". Na clínica de verdade, cada circuito tem o próprio usuário.
    /// Fica restrito à recusa de permissão (UnauthorizedAccessException ou a frase dela).
    /// </summary>
    private static bool EhPermissaoDoVerComo(string[] linhas, int inicio)
    {
        var trecho = string.Join('\n', linhas.Skip(inicio).Take(8));
        return trecho.Contains("System.UnauthorizedAccessException", StringComparison.Ordinal)
               || trecho.Contains("Você não tem permissão para esta ação", StringComparison.Ordinal);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_processo.HasExited)
            {
                _processo.Kill(entireProcessTree: true);
                await _processo.WaitForExitAsync();
            }
        }
        catch (InvalidOperationException)
        {
            // já tinha saído
        }

        await File.WriteAllTextAsync(ArquivoDoRegistro, TodoORegistro());
        _processo.Dispose();
    }

    private string TodoORegistro()
    {
        lock (_trava)
        {
            return _registro.ToString();
        }
    }

    private void Anotar(string? linha)
    {
        if (linha is null)
        {
            return;
        }

        lock (_trava)
        {
            _registro.AppendLine(linha);
        }
    }

    private static Process Iniciar(string conexao, string[] argumentos, string? endereco, bool sistemaVerdadeiro = false)
    {
        var raiz = ConfiguracaoDosRobos.RaizDoRepositorio;
        var inicio = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = raiz,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in new[] { "run", "--no-build", "-c", ConfiguracaoDosRobos.ConfiguracaoDoBuild, "--no-launch-profile", "--project", Path.Combine(raiz, "src", "CDML.Web"), "--" }.Concat(argumentos))
        {
            inicio.ArgumentList.Add(a);
        }

        inicio.Environment["ConnectionStrings__Clinica"] = conexao;
        inicio.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        if (sistemaVerdadeiro)
        {
            // O sistema de verdade sobre o banco fictício: entrada com senha, sem o segundo fator (como na produção, dono 20/11).
            inicio.Environment["Acesso__SegundoFator"] = "false";
        }
        else
        {
            inicio.Environment["Telas__Previa"] = "true";
        }

        // Os robôs entram muitas vezes, todos do mesmo endereço (127.0.0.1): o freio de 10 envios por minuto da entrada, que vale
        // por endereço, barrava um robô depois do outro (429 vira "não encontrada"). O freio continua provado no seu próprio teste
        // (EntradaPeloNavegadorTests); aqui só não pode parar o roteiro. Nunca na clínica.
        inicio.Environment["Acesso__EnviosDaEntradaPorMinuto"] = "600";
        if (ConfiguracaoDosRobos.TreinamentoLigado || ConfiguracaoDosRobos.RelogioFixo is not null)
        {
            // Vídeos de treinamento: a clínica num dia útil de manhã, sempre o mesmo, seja qual for a hora em que o robô roda.
            // Lote "robôs no relógio" (CDML_RELOGIO): a clínica num momento difícil (sexta 17h, domingo 10h, dia útil 23h).
            var agora = ConfiguracaoDosRobos.TreinamentoLigado ? ConfiguracaoDosRobos.AgoraDoTreinamento : ConfiguracaoDosRobos.RelogioFixo!;
            inicio.Environment["Previa__Agora"] = agora;
            // Como na produção (decisão do dono, 20/11/2026): sem o segundo fator, os vídeos não mostram o aplicativo autenticador.
            if (ConfiguracaoDosRobos.TreinamentoLigado) inicio.Environment["Acesso__SegundoFator"] = "false";
            var local = DateTime.ParseExact(agora, "yyyy-MM-dd'T'HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            var fuso = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
            ConfiguracaoDosRobos.DeslocamentoDoRelogio = new DateTimeOffset(local, fuso.GetUtcOffset(local)) - DateTimeOffset.UtcNow;
        }
        // Erro de tela com a exceção inteira no navegador e no relatório (só aqui, nunca na clínica).
        inicio.Environment["DetailedErrors"] = "true";
        inicio.Environment["Logging__Console__FormatterName"] = "simple";
        if (endereco is not null)
        {
            inicio.Environment["ASPNETCORE_URLS"] = endereco;
        }

        return Process.Start(inicio) ?? throw new InvalidOperationException("Não consegui iniciar o dotnet.");
    }

    private static int PortaLivre()
    {
        using var ouvinte = new TcpListener(IPAddress.Loopback, 0);
        ouvinte.Start();
        return ((IPEndPoint)ouvinte.LocalEndpoint).Port;
    }

    [GeneratedRegex(@"vence em 72 h\):\s*(\S+)")]
    private static partial Regex SenhaProvisoria();
}
