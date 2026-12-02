using System.Diagnostics;
using System.Text.Json;
using Microsoft.Playwright;

namespace CDML.Robos.Carga;

/// <summary>Uma pessoa: uma aba, o roteiro do perfil em volta, com 2 a 6 s entre um passo e outro, até a hora de parar.</summary>
internal sealed class UsuarioDaCarga(int numero, PerfilDaCarga perfil, string sessao, Uri endereco, MedicoesDaCarga medicoes, Random sorte,
    IReadOnlyList<string> fichas)
{
    private IPage _p = null!;
    private bool _completo = true;

    public async Task RodarAsync(IBrowser navegador, TimeSpan atraso, DateTimeOffset ate)
    {
        await Task.Delay(atraso);
        await using var contexto = await navegador.NewContextAsync(new()
        {
            BaseURL = endereco.ToString(), StorageState = sessao, Locale = "pt-BR", TimezoneId = "America/Sao_Paulo",
            ViewportSize = new() { Width = 1366, Height = 768 },
        });
        _p = await contexto.NewPageAsync();
        _p.SetDefaultTimeout(ScriptsDaCarga.EsperaDaTela);
        await _p.AddInitScriptAsync(ScriptsDaCarga.VigiaDoCircuito);
        _p.Response += (_, r) => { if (r.Status >= 500) Ocorreu("http-5xx", $"{r.Status} {new Uri(r.Url).PathAndQuery}"); };
        _p.PageError += (_, e) => Ocorreu("erro-de-script", e);
        _p.Console += (_, m) =>
        {
            if (m.Type == "error" && (m.Text.Contains("circuit", StringComparison.OrdinalIgnoreCase) || m.Text.Contains("unhandled", StringComparison.OrdinalIgnoreCase)))
            {
                Ocorreu("erro-do-circuito", m.Text);
            }
        };

        var volta = 0;
        while (DateTimeOffset.UtcNow < ate)
        {
            foreach (var passo in Roteiro())
            {
                if (DateTimeOffset.UtcNow >= ate) break;
                try
                {
                    await passo();
                }
                catch (Exception e) when (e is PlaywrightException or TimeoutException)
                {
                    Ocorreu(e is TimeoutException || e.Message.Contains("Timeout", StringComparison.Ordinal) ? "nao-ficou-pronta" : "falha-na-acao",
                        $"{new Uri(_p.Url).AbsolutePath}: {e.Message.Split('\n')[0]} · {await OQueTravouAsync()}");
                    _completo = true; // recomeça o próximo passo com a página inteira, como a pessoa faria (F5)
                }

                await LerVigiaAsync();
                await Task.Delay(sorte.Next(2_000, 6_000));
            }

            volta++;
            _completo = _completo || volta % 4 == 0; // a cada 4 voltas, a página inteira de novo (F5, aba nova)
        }

        await LerVigiaAsync();
    }

    private IEnumerable<Func<Task>> Roteiro() => perfil switch
    {
        PerfilDaCarga.Recepcao =>
        [
            () => IrAsync("Recepção do dia", "/recepcao", "[data-fila-lida]"),
            () => PopOutAsync("Chegada (pop-out)", "main [data-acao-rapida=chegada]", "[data-fluxo=fluxo-chegada]"),
            () => IrAsync("Agenda", "/recepcao/agenda", "[data-grade-lida]"),
            () => IrAsync("Pacientes", "/recepcao/pacientes", titulo: "Pacientes"),
            BuscarEAbrirFichaAsync,
            () => IrAsync("Recepção do dia", "/recepcao", "[data-fila-lida]"),
            () => PopOutAsync("Receber (pop-out)", "main [data-acao-rapida=receber]", "[role=dialog][aria-modal=true]"),
            () => IrAsync("Entradas e saídas", "/recepcao/caixa", titulo: "Entradas e saídas"),
        ],
        PerfilDaCarga.Medico =>
        [
            () => IrAsync("Meu dia", "/consultorio", "[data-meu-dia-lido=pronto]"),
            AbrirAtendimentoAsync,
            FichaDoAtendimentoAsync,
            FichaDeUmPacienteAsync,   // o Profissional não abre a lista de pacientes: vai direto à ficha (como pelo Meu dia)
            AtendimentosDaFichaAsync,
            AbrirAtendimentoAsync,
        ],
        PerfilDaCarga.Financeiro =>
        [
            () => IrAsync("Contas a receber", "/receber", titulo: "Contas a receber"),
            () => IrAsync("Contas a pagar", "/pagar", titulo: "Contas a pagar"),
            () => IrAsync("Relatórios (RDO)", "/relatorios", "[data-relatorio]"),
        ],
        _ =>
        [
            () => IrAsync("Indicadores", "/indicadores", titulo: "Indicadores"),
            () => IrAsync("Relatórios (RDO)", "/relatorios", "[data-relatorio]"),
            () => IrAsync("Agenda", "/recepcao/agenda", "[data-grade-lida]"),
        ],
    };

    /// <summary>Vai à tela: a página inteira (F5) ou pelo próprio circuito (como o menu) e mede até ela ficar pronta.</summary>
    private async Task IrAsync(string tela, string caminho, string? marcador = null, string? titulo = null)
    {
        var tipo = _completo ? "F5" : "menu";
        var relogio = Stopwatch.StartNew();
        if (_completo)
        {
            await _p.GotoAsync(caminho, new() { WaitUntil = WaitUntilState.Commit });
        }
        else
        {
            await _p.EvaluateAsync("u => Blazor.navigateTo(u)", caminho);
        }

        await EsperarProntaAsync(caminho, prefixo: false, marcador, titulo);
        Medir(tela, tipo, relogio);
        _completo = false;
    }

    /// <summary>Abre um pop-out da linha (Chegou, Receber), mede até ele aparecer e fecha com Esc, sem confirmar nada.</summary>
    private async Task PopOutAsync(string nome, string gatilho, string alvo)
    {
        var botao = _p.Locator(gatilho).First;
        if (await botao.CountAsync() == 0 || !await botao.IsVisibleAsync())
        {
            medicoes.Pulou($"{nome}: ninguém na lista com o botão");
            return;
        }

        var relogio = Stopwatch.StartNew();
        await botao.ClickAsync();
        await _p.Locator(alvo).First.WaitForAsync(new() { State = WaitForSelectorState.Visible });
        Medir(nome, "ação", relogio);
        await Task.Delay(sorte.Next(1_000, 3_000));
        await _p.Keyboard.PressAsync("Escape");
        try
        {
            await _p.Locator(alvo).First.WaitForAsync(new() { State = WaitForSelectorState.Hidden, Timeout = 5_000 });
        }
        catch (TimeoutException)
        {
            _completo = true; // não fechou com Esc: o próximo passo recarrega a página
        }
    }

    /// <summary>Busca "Fict" e mede até a lista dizer "achados na busca"; depois abre a ficha do primeiro achado.</summary>
    private async Task BuscarEAbrirFichaAsync()
    {
        var relogio = Stopwatch.StartNew();
        await _p.Locator("#pa-busca").FillAsync("Fict");
        await _p.WaitForFunctionAsync(
            "() => { const m = document.querySelector('main'); return !!m && !m.querySelector('[data-estado=carregando]') && m.innerText.includes('achados na busca'); }",
            null, new() { Timeout = ScriptsDaCarga.EsperaDaTela, PollingInterval = 25 });
        Medir("Busca de paciente", "ação", relogio);

        var linhas = _p.Locator("main tbody tr[data-linha]");
        var quantas = await linhas.CountAsync();
        var linha = linhas.Nth(sorte.Next(0, Math.Max(1, Math.Min(quantas, 8))));
        if (quantas == 0)
        {
            medicoes.Pulou("Ficha: a busca não achou ninguém");
            return;
        }

        await linha.ClickAsync();
        var abrir = _p.Locator(".sobreposto [data-acao=abrir-ficha]").First;
        await abrir.WaitForAsync(new() { State = WaitForSelectorState.Visible });
        relogio.Restart();
        await abrir.ClickAsync();
        await EsperarProntaAsync("/pacientes/", prefixo: true, "[data-ficha-cab]", null);
        Medir("Ficha do paciente", "menu", relogio);
    }

    /// <summary>A ficha de um paciente fictício (lida antes da carga pela recepção), pelo próprio circuito.</summary>
    private async Task FichaDeUmPacienteAsync()
    {
        if (fichas.Count == 0)
        {
            medicoes.Pulou("Ficha: nenhum paciente achado antes da carga");
            return;
        }

        var id = fichas[sorte.Next(fichas.Count)];
        await IrAsync("Ficha do paciente", "/pacientes/" + id, "[data-ficha-cab]");
    }

    /// <summary>Na ficha, a aba Atendimentos (pelo endereço, como o clique na aba).</summary>
    private async Task AtendimentosDaFichaAsync()
    {
        var caminho = new Uri(_p.Url).AbsolutePath;
        if (!caminho.StartsWith("/pacientes/", StringComparison.Ordinal))
        {
            medicoes.Pulou("Aba Atendimentos: não estava numa ficha");
            return;
        }

        var relogio = Stopwatch.StartNew();
        await _p.EvaluateAsync("u => Blazor.navigateTo(u)", caminho + "?aba=atendimentos");
        // A aba pronta: a lista OU o "Nenhum atendimento" (o paciente sem atendimento não tem a lista; a carga de 30/11 acusou 22
        // fichas "não prontas" que só não tinham atendimento: defeito do robô, não da tela).
        await _p.WaitForFunctionAsync(
            """
            () => location.search.includes('aba=atendimentos') && !document.querySelector('main [data-estado=carregando]')
                  && (!!document.querySelector('main [aria-label=Atendimentos]')
                      || [...document.querySelectorAll('main [data-estado=vazio]')].some(e => e.innerText.includes('Nenhum atendimento')))
            """, null, new() { Timeout = ScriptsDaCarga.EsperaDaTela, PollingInterval = 25 });
        Medir("Ficha · aba Atendimentos", "menu", relogio);
    }

    /// <summary>Abre um atendimento (o "Ver" do Meu dia ou o "Abrir" da ficha) e mede até a evolução aparecer. Não digita nada: o
    /// atendimento grava sozinho o que se digita, e a prova de carga só lê (revisão da Clínica, 30/11/2026).</summary>
    private async Task AbrirAtendimentoAsync()
    {
        var ver = _p.Locator("main [data-acao=ver], main [data-acao=ver-atendimento], main a[href*='consultorio/atendimento/']");
        var quantos = await ver.CountAsync();
        if (quantos == 0)
        {
            medicoes.Pulou($"Atendimento: nada para abrir em {new Uri(_p.Url).AbsolutePath.Split('/').Skip(1).FirstOrDefault()}");
            return;
        }

        ver = ver.Nth(sorte.Next(0, Math.Min(quantos, 5)));

        var relogio = Stopwatch.StartNew();
        await ver.ClickAsync();
        await EsperarProntaAsync("/consultorio/atendimento/", prefixo: true, "main h1.atendimento-faixa__nome", null);
        Medir("Atendimento", "menu", relogio);
    }

    /// <summary>Do atendimento, a ficha do paciente (o link do nome).</summary>
    private async Task FichaDoAtendimentoAsync()
    {
        var link = _p.Locator("main a[href*='pacientes/']").First;
        if (!new Uri(_p.Url).AbsolutePath.StartsWith("/consultorio/atendimento/", StringComparison.Ordinal) || await link.CountAsync() == 0)
        {
            medicoes.Pulou("Ficha pelo atendimento: sem link para a ficha");
            return;
        }

        var relogio = Stopwatch.StartNew();
        await link.ClickAsync();
        await EsperarProntaAsync("/pacientes/", prefixo: true, "[data-ficha-cab]", null);
        Medir("Ficha do paciente", "menu", relogio);
    }

    /// <summary>
    /// Espera a tela ficar pronta. Passou da espera: continua reprovando, mas antes espera mais um tanto para dizer QUANDO ela
    /// ficou pronta ("pronta em 30,2 s": travou e voltou; "nem em 60 s": não voltou). v101: a carga reprovou com a tela já pronta
    /// na hora do retrato, e não dava para separar a tela lenta da que nunca abre.
    /// </summary>
    private async Task EsperarProntaAsync(string caminho, bool prefixo, string? marcador, string? titulo)
    {
        var argumentos = new { caminho, prefixo, marcador, titulo };
        var relogio = Stopwatch.StartNew();
        try
        {
            await _p.WaitForFunctionAsync(ScriptsDaCarga.Pronta, argumentos, new() { Timeout = ScriptsDaCarga.EsperaDaTela, PollingInterval = 25 });
        }
        catch (TimeoutException primeira)
        {
            string quando;
            try
            {
                await _p.WaitForFunctionAsync(ScriptsDaCarga.Pronta, argumentos, new() { Timeout = ScriptsDaCarga.EsperaDaTela, PollingInterval = 25 });
                quando = $"pronta só em {relogio.Elapsed.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} s";
            }
            catch (Exception e) when (e is TimeoutException or PlaywrightException)
            {
                quando = $"não ficou pronta nem em {relogio.Elapsed.TotalSeconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture)} s";
            }

            throw new TimeoutException($"{primeira.Message.Split('\n')[0]} ({quando}, {DateTimeOffset.UtcNow:HH:mm:ss} UTC)", primeira);
        }
    }

    private void Medir(string tela, string tipo, Stopwatch relogio) =>
        medicoes.Anotar(new Medida(DateTimeOffset.UtcNow, numero, perfil, tela, tipo, relogio.ElapsedMilliseconds));

    private void Ocorreu(string tipo, string detalhe) => medicoes.Anotar(new Ocorrencia(DateTimeOffset.UtcNow, numero, perfil, tipo, detalhe));

    /// <summary>O que a tela mostrava quando não ficou pronta: o h1, se o cabeçalho da ficha existe e cada bloco ainda em "carregando".</summary>
    private async Task<string> OQueTravouAsync()
    {
        try
        {
            return await _p.EvaluateAsync<string>("""
                () => {
                  const m = document.querySelector('main');
                  if (!m) return 'sem main';
                  const h1 = (m.querySelector('h1')?.innerText || '').trim().slice(0, 60);
                  const cab = !!document.querySelector('[data-ficha-cab]');
                  const carregando = [...m.querySelectorAll('[data-estado=carregando]')].map(e => {
                    const dono = e.closest('section[aria-label],[data-aba],[id]');
                    return (dono ? (dono.getAttribute('aria-label') || dono.getAttribute('data-aba') || dono.id) : e.className).slice(0, 50);
                  });
                  const falha = (m.innerText.match(/Falha[^\n]{0,60}/) || [''])[0];
                  return `h1="${h1}" cabeçalho=${cab} carregando=[${carregando.join(' | ')}] ${falha}`;
                }
                """);
        }
        catch (PlaywrightException)
        {
            return "página indisponível";
        }
    }

    /// <summary>Esvazia o que o vigia da página anotou desde a última leitura.</summary>
    private async Task LerVigiaAsync()
    {
        if (_p.IsClosed) return;
        try
        {
            var json = await _p.EvaluateAsync<string>("() => { const v = sessionStorage.getItem('__carga') || '[]'; sessionStorage.setItem('__carga', '[]'); return v; }");
            using var doc = JsonDocument.Parse(json);
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                var em = DateTimeOffset.FromUnixTimeMilliseconds(e.GetProperty("em").GetInt64());
                medicoes.Anotar(new Ocorrencia(em, numero, perfil, e.GetProperty("t").GetString() ?? "?", e.GetProperty("d").GetString() ?? string.Empty));
            }
        }
        catch (PlaywrightException)
        {
            // a página estava recarregando: o vigia guarda no sessionStorage e a próxima leitura pega
        }
    }
}
