using CDML.Robos.Apoio;
using Microsoft.Playwright;

namespace CDML.Robos.Roteiro;

/// <summary>
/// As telas da Recepção e do Consultório em cada tamanho de aparelho (dono, 19/11/2026: "tornar todo o projeto responsivo
/// pra caber em todas as telas"): celular (390), tablet em pé (768), tablet deitado ou notebook pequeno (1024) e notebook
/// (1366). Para cada tela e largura, salva a página inteira em CDML_CAPTURAS/&lt;tela&gt;/&lt;largura&gt;.png e mede por
/// dentro (texto que sai da caixa, espremido, encavalado, rolagem de lado). Só roda com CDML_CAPTURAS: é a ferramenta de
/// quem redesenha; a régua que barra o PR continua nos robôs Toda_tela_abre_inteira_* e Telas_de_detalhe_inteiras_*.
/// </summary>
public sealed class ResponsivoDaRecepcaoEDoConsultorioTests(AmbienteDosRobos ambiente) : RoboBase(ambiente)
{
    private static readonly (int Largura, int Altura)[] Tamanhos = [(390, 844), (768, 1024), (1024, 768), (1366, 800)];

    /// <summary>(nome da pasta, perfil do "ver como", endereço, seletor a clicar depois de abrir, ou nulo).</summary>
    private static readonly (string Nome, string Perfil, string Endereco, string? Clique)[] Telas =
    [
        ("recepcao-do-dia-carregando", "recepcao", "/recepcao", "@carregando"),
        ("recepcao-do-dia", "recepcao", "/recepcao", null),
        ("recepcao-do-dia-detalhe", "recepcao", "/recepcao", "main tbody tr[data-linha]"),
        ("agenda-carregando", "recepcao", "/recepcao/agenda", "@carregando"),
        ("agenda", "recepcao", "/recepcao/agenda", null),
        ("agenda-agendar", "recepcao", "/recepcao/agenda", "[data-acao-da-pagina] .botao--principal, [data-acoes-da-pagina] .botao--principal"),
        ("pacientes", "recepcao", "/recepcao/pacientes", null),
        ("pacientes-detalhe", "recepcao", "/recepcao/pacientes", "main tbody tr[data-linha]"),
        ("caixa-do-balcao", "recepcao", "/recepcao/caixa", null),
        ("salas-e-painel", "recepcao", "/recepcao/salas", null),
        ("recados-e-pendencias", "recepcao", "/recepcao/pendencias", null),
        ("recados", "recepcao", "/recados", null),
        ("pacientes-ficha", "recepcao", "/recepcao/pacientes", "main tbody tr[data-linha] ;; .sobreposto [data-acao=abrir-ficha]"),
        ("meu-dia", "profissional", "/consultorio", null),
        ("atendimento", "profissional", "/consultorio", "main [data-acao=atender]:not([disabled]), main [data-acao=continuar]"),
        ("atendimento-finalizado", "profissional", "/consultorio", "@finalizar"),
        ("minha-agenda", "profissional", "/minha-agenda", null),
        ("triagem", "enfermagem", "/consultorio/triagem", null),
        ("documentos", "profissional", "/consultorio/documentos", null),
    ];

    [FatoDoRoteiro]
    public async Task Capturas_responsivas_da_recepcao_e_do_consultorio()
    {
        if (Environment.GetEnvironmentVariable("CDML_CAPTURAS") is not { Length: > 0 } pasta) return;
        var relatorio = new List<string>();
        foreach (var (largura, altura) in Tamanhos)
        {
            await RodarAsync($"Responsivo · Recepção e Consultório em {largura}", async s =>
            {
                var p = s.Pagina;
                foreach (var (nome, perfil, endereco, clique) in Telas)
                {
                    s.Passo($"{nome} em {largura}");
                    await p.GotoAsync($"/previa/ver-como?perfil={perfil}");
                    await s.EsperarAsync();
                    if (clique == "@finalizar")
                    {
                        // O atendimento finalizado (vídeo do dono, 20/11): a prévia não traz um pronto, então o robô finaliza o que está
                        // em curso (uma vez; nas larguras seguintes reabre o mesmo pelo "Ver" do Meu dia) e captura a leitura.
                        await s.IrParaAsync("/consultorio");
                        await s.EsperarAsync();
                        var ver = p.Locator("main [data-acao=ver]");
                        if (await ver.CountAsync() == 0)
                        {
                            var abrir = p.Locator("main [data-acao=continuar], main [data-acao=atender]:not([disabled])");
                            if (await abrir.CountAsync() == 0) { relatorio.Add($"{largura} {nome}: nenhum atendimento para finalizar"); continue; }
                            await abrir.First.ClickAsync();
                            await s.EsperarAsync();
                            var texto = p.Locator("#at-texto");
                            if (await texto.CountAsync() > 0 && string.IsNullOrWhiteSpace(await texto.InputValueAsync())) await texto.FillAsync("Exame físico sem alterações. Texto fictício do robô.");
                            await p.Locator("[data-acao=finalizar]").First.ClickAsync();
                            var confirmar = Ajuda.Confirmacao(p, "Finalizar");
                            await confirmar.GetByRole(AriaRole.Button, new() { Name = "Finalizar", Exact = true }).ClickAsync();
                            await s.EsperarAsync();
                            await s.IrParaAsync("/consultorio");
                            await s.EsperarAsync();
                        }

                        if (await p.Locator("main [data-acao=ver]").CountAsync() == 0) { relatorio.Add($"{largura} {nome}: sem \"Ver\" depois de finalizar"); continue; }
                        await p.Locator("main [data-acao=ver]").First.ClickAsync();
                        await s.EsperarAsync();
                        await p.WaitForTimeoutAsync(400);
                        var dirF = Path.Combine(pasta, nome);
                        Directory.CreateDirectory(dirF);
                        await p.ScreenshotAsync(new() { Path = Path.Combine(dirF, $"{largura}.png"), FullPage = true });
                        var probF = new List<string>(await TelaCortada.EspremidoPorDentroAsync(p));
                        probF.AddRange(await TelaCortada.CortadoPelaJanelaAsync(p));
                        relatorio.Add(probF.Count == 0 ? $"{largura} {nome}: ok" : $"{largura} {nome}: {string.Join(" · ", probF)}");
                        continue;
                    }

                    if (clique == "@carregando")
                    {
                        // D004: o que a pessoa vê no primeiro meio segundo (antes de a fila chegar): esqueleto, nunca branco.
                        await p.GotoAsync(endereco.TrimStart('/'), new() { WaitUntil = WaitUntilState.Commit });
                        await p.WaitForTimeoutAsync(500);
                        var dirC = Path.Combine(pasta, nome);
                        Directory.CreateDirectory(dirC);
                        await p.ScreenshotAsync(new() { Path = Path.Combine(dirC, $"{largura}.png") });
                        var vazio = await p.EvaluateAsync<bool>("() => { const m = document.querySelector('main'); return !!m && m.innerText.trim().length < 40 && !m.querySelector('.esqueleto'); }");
                        relatorio.Add(vazio ? $"{largura} {nome}: BRANCO no carregamento (sem esqueleto)" : $"{largura} {nome}: ok");
                        await s.EsperarAsync();
                        continue;
                    }

                    await s.IrParaAsync(endereco);
                    await s.EsperarAsync();
                    var semAlvo = false;
                    // Vários cliques seguidos: separados por ";;" (a linha da lista e depois "Abrir a ficha").
                    foreach (var passo in (clique ?? string.Empty).Split(";;", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var alvo = p.Locator(passo);
                        if (await alvo.CountAsync() == 0) { relatorio.Add($"{largura} {nome}: nada para clicar ({passo})"); semAlvo = true; break; }
                        await alvo.First.ClickAsync();
                        await s.EsperarAsync();
                        await p.WaitForTimeoutAsync(400);   // a entrada do pop-out (320 ms) termina antes da foto
                    }

                    if (semAlvo) continue;

                    var dir = Path.Combine(pasta, nome);
                    Directory.CreateDirectory(dir);
                    await p.ScreenshotAsync(new() { Path = Path.Combine(dir, $"{largura}.png"), FullPage = true });
                    var problemas = new List<string>(await TelaCortada.EspremidoPorDentroAsync(p));
                    problemas.AddRange(await TelaCortada.CortadoPelaJanelaAsync(p));
                    relatorio.Add(problemas.Count == 0 ? $"{largura} {nome}: ok" : $"{largura} {nome}: {string.Join(" · ", problemas)}");
                    if (clique is not null) await p.Keyboard.PressAsync("Escape");
                }

                await p.GotoAsync("/previa/ver-como?perfil=master");
            }, largura, altura, toque: largura < 1024);
        }

        await File.WriteAllLinesAsync(Path.Combine(pasta, "medidas-recepcao-e-consultorio.txt"), relatorio);
    }
}
