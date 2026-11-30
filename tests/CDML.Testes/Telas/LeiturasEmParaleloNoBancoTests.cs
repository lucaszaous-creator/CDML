using System.Reflection;
using CDML.Aplicacao.Analise;
using CDML.Aplicacao.Cobranca;
using CDML.Aplicacao.Consultorio;
using CDML.Aplicacao.Faturamento;
using CDML.Aplicacao.Financeiro;
using CDML.Aplicacao.Portas;
using CDML.Aplicacao.Recepcao;
using CDML.Infraestrutura;
using CDML.Infraestrutura.Cobranca;
using CDML.Infraestrutura.Recepcao;
using CDML.Integracoes;
using CDML.Testes.Acesso.Apoio;
using CDML.Web;
using CDML.Web.Contratos;
using CDML.Web.Entrada;
using CDML.Web.Ligacoes;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CDML.Testes.Telas;

/// <summary>
/// As telas que leem em paralelo (Task.WhenAll) num PostgreSQL de verdade, com o registro do Program.cs. No Blazor Server o
/// escopo do circuito vive a tela inteira; se duas leituras dividissem o mesmo BancoCdml, o EF recusaria com "A second
/// operation was started on this context". O controle prova que o teste enxerga esse erro; a prova principal mostra que as
/// telas não o têm, porque cada chamada a um contrato de tela abre o próprio escopo (PorOperacao), com o próprio banco.
/// </summary>
public sealed class LeiturasEmParaleloNoBancoTests
{
    private const int Rodadas = 25;

    /// <summary>As telas com Task.WhenAll de leituras (levantamento de 18/11/2026).</summary>
    private static readonly string[] TelasQueLeemEmParalelo =
    [
        "CDML.Web.Telas.Recepcao.FichaCompleta", "CDML.Web.Telas.Recepcao.Retencao", "CDML.Web.Telas.Recepcao.RecadosEPendencias",
        "CDML.Web.Telas.Recepcao.MeusRecados", "CDML.Web.Telas.Recepcao.PacienteNaChegada", "CDML.Web.Telas.Recepcao.RegrasDeRetencao",
        "CDML.Web.Telas.Recepcao.RecepcaoDoDia", "CDML.Web.Telas.Faturamento.Auditoria", "CDML.Web.Telas.Consultorio.MeuDia",
        "CDML.Web.Telas.Consultorio.Atendimento", "CDML.Web.Telas.Configuracao.ServicosEPrecos",
    ];

    /// <summary>
    /// A lista acima não envelhece: toda tela .razor com Task.WhenAll no código precisa estar nela (e passar pela conferência
    /// de baixo). Tela nova que lê em paralelo e não entrou aqui reprova.
    /// </summary>
    [Fact]
    public void Toda_tela_com_Task_WhenAll_esta_na_lista_conferida()
    {
        var raiz = new DirectoryInfo(AppContext.BaseDirectory);
        while (raiz is not null && !File.Exists(Path.Combine(raiz.FullName, "CDML.sln")))
        {
            raiz = raiz.Parent;
        }

        raiz.Should().NotBeNull("o teste roda dentro do repositório");
        // v98 (item 10): a tela dividida em partes (Tela.Parte.razor.cs) conta como a própria tela.
        var web = Path.Combine(raiz!.FullName, "src", "CDML.Web");
        var telas = Directory.EnumerateFiles(web, "*.razor", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(web, "*.razor.cs", SearchOption.AllDirectories))
            .Where(f => File.ReadAllText(f).Contains("Task.WhenAll", StringComparison.Ordinal))
            .Select(f => Path.GetFileName(f).Split('.')[0])
            .Distinct()
            .ToList();
        telas.Should().NotBeEmpty();
        telas.Should().OnlyContain(t => TelasQueLeemEmParalelo.Any(n => n.EndsWith("." + t, StringComparison.Ordinal)),
            "tela com Task.WhenAll entra em TelasQueLeemEmParalelo, para provar que cada leitura abre o próprio escopo");
    }

    /// <summary>O que uma tela injeta sem ir ao banco (não precisa de escopo próprio).</summary>
    private static readonly HashSet<string> SemBanco =
    [
        "IUsuarioAtual", "IRelogio", "Notificacoes", "Dialogos", "NavigationManager", "IJSRuntime", "ILogger`1", "TituloDaTela",
        // A fábrica não vai ao banco: cada uso abre o próprio escopo (escopo por chamada), como o PorOperacao.
        "IServiceScopeFactory",
    ];

    [Fact]
    public void Toda_tela_que_le_em_paralelo_so_injeta_contratos_com_escopo_proprio_ou_servicos_sem_banco()
    {
        var web = typeof(RegistroDasTelas).Assembly;
        var servicos = new ServiceCollection();
        servicos.AddTelas();
        var contratosPorOperacao = servicos
            // O serviço de recursos (feature flags) é contrato da aplicação, mas a tela o recebe por PorOperacao (RegistroDasTelas).
            .Where(d => d.ImplementationFactory is not null && d.ServiceType.IsInterface
                        && (d.ServiceType.Assembly == web || d.ServiceType == typeof(CDML.Aplicacao.Recursos.IServicoDeRecursos)))
            .Select(d => d.ServiceType).ToHashSet();

        foreach (var nome in TelasQueLeemEmParalelo)
        {
            var tela = web.GetType(nome);
            tela.Should().NotBeNull($"a tela {nome} existe");
            var injetados = tela!.GetProperties(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
                .Where(p => p.GetCustomAttribute<InjectAttribute>() is not null).Select(p => p.PropertyType).ToList();
            injetados.Should().NotBeEmpty();
            foreach (var tipo in injetados)
            {
                (SemBanco.Contains(tipo.Name) || contratosPorOperacao.Contains(tipo)).Should()
                    .BeTrue($"{tela.Name} injeta {tipo.Name}: numa tela que lê em paralelo, só contrato com escopo por chamada (Ligar/PorOperacao) ou serviço sem banco");
            }
        }
    }

    [FatoComPostgres]
    public async Task Controle_duas_leituras_no_mesmo_escopo_quebram_no_PostgreSQL()
    {
        await using var app = await AplicacaoAsync();
        await using var escopo = app.Services.CreateAsyncScope();
        var consultas = escopo.ServiceProvider.GetRequiredService<IConsultasDaRecepcao>();
        var hoje = new DateOnly(2026, 11, 18);

        var erros = new List<Exception>();
        for (var i = 0; i < Rodadas && erros.Count == 0; i++)
        {
            try
            {
                await Task.WhenAll(consultas.FilaAsync(hoje), consultas.FilaAsync(hoje));
            }
            catch (InvalidOperationException e)
            {
                erros.Add(e);
            }
        }

        erros.Should().NotBeEmpty("duas leituras no MESMO DbContext ao mesmo tempo é o erro do projeto anterior; o teste precisa enxergá-lo");
        erros[0].Message.Should().Contain("A second operation was started on this context");
    }

    [FatoComPostgres]
    public async Task As_leituras_em_paralelo_das_telas_passam_pelo_registro_real_sem_dividir_o_banco()
    {
        await using var app = await AplicacaoAsync();

        // Um "circuito": o escopo que a tela recebe e mantém. As leituras saem dele, em paralelo, como nas telas.
        await using var circuito = app.Services.CreateAsyncScope();
        var sp = circuito.ServiceProvider;
        var consultorio = sp.GetRequiredService<IConsultorioNaTela>();
        var agenda = sp.GetRequiredService<IAgendaNaTela>();
        var auditoria = sp.GetRequiredService<IAuditoriaNaTela>();
        var lotes = sp.GetRequiredService<ILotesNaTela>();
        var paciente = Guid.NewGuid();
        var hoje = new DateOnly(2026, 11, 18);

        for (var i = 0; i < Rodadas; i++)
        {
            // MeuDia.razor:148, FichaCompleta.razor:162 e Auditoria.razor:331, todos ao mesmo tempo.
            Func<Task> ato = () => Task.WhenAll(
                consultorio.FilaAsync(), agenda.MinhaAgendaAsync(hoje),
                consultorio.HistoricoAsync(paciente), consultorio.AnexosAsync(paciente),
                auditoria.LerAsync(), lotes.LerAsync());
            await ato.Should().NotThrowAsync("cada chamada a um contrato de tela abre o próprio escopo, com o próprio BancoCdml");
        }
    }

    /// <summary>A aplicação com os registros do Program.cs, na mesma ordem, sobre um banco de teste (sem subir o servidor).</summary>
    private static async Task<AplicacaoDeTeste> AplicacaoAsync()
    {
        var banco = await BancoDeTeste.CriarAsync();
        var pasta = Directory.CreateTempSubdirectory("cdml-chaves-").FullName;
        var b = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testes", ApplicationName = typeof(RegistroDasTelas).Assembly.GetName().Name });
        b.Configuration["ConnectionStrings:Clinica"] = banco.Conexao;
        b.Configuration["Acesso:PastaDasChaves"] = pasta;
        b.Configuration["Cobranca:TarefaLigada"] = "false";
        b.Configuration["Financeiro:TarefasLigadas"] = "false";
        b.Logging.ClearProviders();
        b.Services.AddInfraestrutura(b.Configuration);
        b.Services.AddIntegracoes(b.Configuration);
        b.Services.AddAcesso(b.Configuration, b.Environment);
        b.Services.AddFinanceiro();
        b.Services.AddFaturamento();
        b.Services.AddRecepcao();
        b.Services.AddConsultorio();
        b.Services.AddDicom(); // imagens DICOM em PDF (v84), como no Program
        b.Services.AddAnalise();
        b.Services.AddCobranca();
        b.Services.AddCobrancaNaInfraestrutura(b.Configuration);
        b.Services.AddWhatsAppNaInfraestrutura(b.Configuration);
        b.Services.AddPedidosDoPortalNaInfraestrutura(b.Configuration);
        b.Services.AddTelas();

        // Quem está na tela: pode tudo (assim as leituras não param na permissão antes de ir ao banco).
        b.Services.AddScoped<IUsuarioAtual, QuemPodeTudo>();
        return new AplicacaoDeTeste(b.Build(), banco, pasta);
    }

    private sealed class QuemPodeTudo : IUsuarioAtual
    {
        public Guid? Id { get; } = Guid.NewGuid();

        public string Nome => "Gestora Exemplo";

        public bool Pode(string permissao) => true;
    }

    private sealed class AplicacaoDeTeste(WebApplication app, BancoDeTeste banco, string pasta) : IAsyncDisposable
    {
        public IServiceProvider Services => app.Services;

        public async ValueTask DisposeAsync()
        {
            await app.DisposeAsync();
            await banco.DisposeAsync();
            Directory.Delete(pasta, recursive: true);
        }
    }
}
