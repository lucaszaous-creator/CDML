using CDML.Robos.Apoio;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace CDML.Robos.Roteiro;

/// <summary>
/// O portal do paciente em cada aparelho (dono, 20/11/2026: o portal vai à cliente e tem de parecer e se comportar como um
/// aplicativo). A recepção gera o acesso de um paciente fictício; o paciente entra, cria a senha e passa pelo início, as
/// consultas, a marcação, os documentos e o PIX, em 390, 768, 1024 e 1366. Mede por dentro (nada sai da caixa, nada
/// espremido, nada cortado pela janela) e, com CDML_CAPTURAS, salva &lt;tela&gt;/&lt;largura&gt;.png.
/// </summary>
public sealed class PortalDoPacienteResponsivoTests(AmbienteDosRobos ambiente) : RoboBase(ambiente)
{
    private const string SenhaNova = "Portal-Ficticio-2026";
    private static readonly (int Largura, int Altura)[] Tamanhos = [(390, 844), (768, 1024), (1024, 768), (1366, 800)];

    [FatoDoRoteiro]
    public async Task Portal_do_paciente_inteiro_em_todo_aparelho()
    {
        var pasta = Environment.GetEnvironmentVariable("CDML_CAPTURAS");
        string usuario = string.Empty, senha = string.Empty;
        await RodarAsync("Portal · a recepção gera o acesso", async s =>
        {
            var p = s.Pagina;
            await p.GotoAsync("/previa/ver-como?perfil=master");
            await s.EsperarAsync();
            await s.IrParaAsync("/recepcao/pacientes");
            await p.Locator("main tbody tr[data-linha]").First.ClickAsync();
            await s.EsperarAsync();
            await p.Locator(".sobreposto [data-acao=acesso-portal]").First.ClickAsync();
            await s.EsperarAsync();
            await p.Locator("[data-flutuante=portal] [data-acao=gerar-portal]").ClickAsync();
            await Expect(p.Locator("[data-acesso-gerado] [data-usuario]")).ToBeVisibleAsync();
            usuario = (await p.Locator("[data-acesso-gerado] [data-usuario]").InnerTextAsync()).Trim();
            senha = (await p.Locator("[data-acesso-gerado] [data-senha]").InnerTextAsync()).Trim();
        });

        var falhas = new List<string>();
        var primeira = true;
        foreach (var (largura, altura) in Tamanhos)
        {
            await using var contexto = await Ambiente.Navegador.NewContextAsync(new()
            {
                BaseURL = Ambiente.Servidor.Endereco, Locale = "pt-BR", TimezoneId = "America/Sao_Paulo",
                ViewportSize = new() { Width = largura, Height = altura }, HasTouch = largura < 1024, IsMobile = largura < 768,
            });
            var p = await contexto.NewPageAsync();

            async Task ConferirAsync(string tela)
            {
                await p.WaitForLoadStateAsync(LoadState.NetworkIdle);
                if (pasta is { Length: > 0 })
                {
                    var dir = Path.Combine(pasta, tela);
                    Directory.CreateDirectory(dir);
                    await p.ScreenshotAsync(new() { Path = Path.Combine(dir, $"{largura}.png"), FullPage = true });
                }

                var problemas = new List<string>(await TelaCortada.EspremidoPorDentroAsync(p));
                problemas.AddRange(await TelaCortada.CortadoPelaJanelaAsync(p));
                if (problemas.Count > 0) falhas.Add($"{largura} {tela}: {string.Join(" · ", problemas)}");
            }

            await p.GotoAsync("/portal/entrar");
            await ConferirAsync("portal-entrar");
            await p.Locator("#pe-usuario").FillAsync(usuario);
            await p.Locator("#pe-senha").FillAsync(primeira ? senha : SenhaNova);
            await p.Locator("form.portal__formulario button[type=submit]").ClickAsync();
            if (primeira)
            {
                await Expect(p).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/portal/nova-senha"));
                await ConferirAsync("portal-nova-senha");
                await p.Locator("#pn-atual").FillAsync(senha);
                await p.Locator("#pn-nova").FillAsync(SenhaNova);
                await p.Locator("#pn-confirmacao").FillAsync(SenhaNova);
                await p.Locator("form.portal__formulario button[type=submit]").ClickAsync();
                primeira = false;
            }

            await Expect(p).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/portal(\\?.*)?$"));
            await ConferirAsync("portal-inicio");
            await p.GotoAsync("/portal/consultas");
            await ConferirAsync("portal-consultas");
            if (await p.Locator("#pc-prof option").CountAsync() > 0)
            {
                var prof = await p.Locator("#pc-prof option").First.GetAttributeAsync("value");
                var dia = DateTime.Today.AddDays(1);
                while (dia.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) dia = dia.AddDays(1);
                await p.GotoAsync($"/portal/consultas?profissional={prof}&dia={dia:yyyy-MM-dd}#marcar");
                await ConferirAsync("portal-marcar");
            }

            await p.GotoAsync("/portal/documentos");
            await ConferirAsync("portal-documentos");
            await p.GotoAsync("/portal/pagar");
            await ConferirAsync("portal-pix");
        }

        Assert.True(falhas.Count == 0, "Portal com problema:\n" + string.Join("\n", falhas));
    }
}
