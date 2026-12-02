using System.Globalization;
using System.Text.RegularExpressions;
using CDML.Robos.Apoio;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace CDML.Robos.Roteiro;

/// <summary>
/// v100 (dono, 01/12/2026): os botões do WhatsApp do balcão na Recepção do dia, pelo menu real, em 1366, 1024, 768 e 390 (toque).
/// Cada horário aberto com celular tem "Enviar confirmação" e "Confirmar presença", links wa.me para o celular do paciente numa aba
/// nova; no toque, o alvo tem 48 px; o clique grava a trilha e a linha mostra o selo (o robô não segue o link).
/// v101 (CI das 23h36, lição 44): o robô pegava "o primeiro horário aberto com celular" da prévia, e à noite só sobravam horários de
/// outros robôs, sem celular. Agora ele cadastra o próprio paciente (celular fictício), marca o próximo horário livre pelo guia (à
/// noite, amanhã) e abre a Recepção do dia NAQUELE dia: não depende da hora nem do que os outros robôs fizeram.
/// </summary>
public sealed class WhatsAppNaRecepcaoTests(AmbienteDosRobos ambiente) : RoboBase(ambiente)
{
    private Task Provar(string nome, int largura, int altura, bool toque) => RodarAsync($"Roteiro · WhatsApp na recepção ({nome})", async s =>
    {
        var p = s.Pagina;
        try
        {
            await ProvarAsync(s, p, largura, toque);
        }
        finally
        {
            await p.GotoAsync("/previa/ver-como?perfil=master");   // a prévia é de todos os robôs (revisão, linha 69)
        }
    }, largura: largura, altura: altura, toque: toque);

    private static async Task ProvarAsync(Sessao s, IPage p, int largura, bool toque)
    {
        s.Passo("prévia: ver como Recepção; menu Recepção › Recepção do dia (o dia da clínica, do relógio dela)");
        await s.IrParaAsync("/previa/ver-como?perfil=recepcao");
        await Menu.IrAsync(s, "Recepção", "Recepção do dia");
        await Expect(p).ToHaveURLAsync(new Regex("/recepcao"), new() { Timeout = 15_000 });
        await p.Locator("[data-fila-lida]").WaitForAsync(new() { State = WaitForSelectorState.Attached, Timeout = 15_000 });
        var hoje = DateOnly.ParseExact(await p.Locator("h2[data-dia]").First.GetAttributeAsync("data-dia") ?? string.Empty, "yyyy-MM-dd", CultureInfo.InvariantCulture);

        var sufixo = Ajuda.Sufixo();
        var paciente = $"Vera Fictícia Zap {sufixo}";
        s.Passo($"cadastrar \"{paciente}\" com celular fictício");
        await s.IrParaAsync("/recepcao/pacientes");
        await p.GetByRole(AriaRole.Button, new() { Name = "Novo paciente" }).ClickAsync();
        var ficha = Ajuda.Janela(p, "Novo paciente");
        await ficha.Locator("#pa-nome").FillAsync(paciente);
        await ficha.Locator("#pa-nascimento").FillAsync("12/03/1985");
        await ficha.Locator("#pa-telefone").FillAsync($"(11) 90000-{sufixo}");
        await ficha.GetByRole(AriaRole.Button, new() { Name = "Cadastrar", Exact = true }).ClickAsync();
        await Expect(ficha).ToBeHiddenAsync();

        s.Passo("o próximo horário livre pelo guia (à noite cai amanhã)");
        await s.IrParaAsync("/recepcao/agenda");
        await Ajuda.SairDoFeriadoNaAgendaAsync(p);
        await p.Locator("[data-acoes-da-pagina] [data-acao=agendar]").ClickAsync();
        var (quando, _) = await Ajuda.AgendarPeloGuiaAsync(p, paciente, "Dra. Lívia Moraes", "Consulta", "Particular");
        await Ajuda.FecharOGuiaAsync(p);
        var diaEMes = Regex.Match(quando, "([0-9]{2})/([0-9]{2})");
        Assert.True(diaEMes.Success, $"o guia diz o dia do horário (\"{quando}\")");
        var mes = int.Parse(diaEMes.Groups[2].Value, CultureInfo.InvariantCulture);
        var dia = new DateOnly(mes < hoje.Month ? hoje.Year + 1 : hoje.Year, mes, int.Parse(diaEMes.Groups[1].Value, CultureInfo.InvariantCulture));

        s.Passo($"Recepção do dia em {dia:dd/MM}: a linha de {paciente}");
        await Menu.IrAsync(s, "Recepção", "Recepção do dia");
        if (dia != hoje) await s.IrParaAsync($"/recepcao?dia={dia:yyyy-MM-dd}");
        await Expect(p.Locator($"h2[data-dia='{dia:yyyy-MM-dd}']")).ToBeAttachedAsync(new() { Timeout = 15_000 });
        await p.Locator("[data-fila-lida]").WaitForAsync(new() { State = WaitForSelectorState.Attached, Timeout = 15_000 });

        s.Passo("os dois links wa.me de um horário aberto, com o número e o texto prontos, numa aba nova");
        var linha = p.Locator("tbody tr").Filter(new() { HasText = paciente }).Locator("[data-whatsapp-da-linha]:has([data-whatsapp-menu])").First;
        await Expect(linha).ToBeVisibleAsync(new() { Timeout = 15_000 });
        var menu = linha.Locator("[data-whatsapp-menu]");
        if (toque)
        {
            var caixaDoMenu = await menu.BoundingBoxAsync();
            Assert.True(caixaDoMenu is { Height: >= 47.5f }, $"no toque o botão tem 48 px (tem {caixaDoMenu?.Height})");
        }

        await menu.ClickAsync();
        var aviso = linha.Locator("a[data-whatsapp=aviso]");
        var pedido = linha.Locator("a[data-whatsapp=pedido]");
        await Expect(aviso).ToHaveAttributeAsync("href", new Regex(@"^https://wa\.me/55\d{10,11}\?text=."));
        await Expect(pedido).ToHaveAttributeAsync("href", new Regex(@"^https://wa\.me/55\d{10,11}\?text=.*SIM"));
        await Expect(aviso).ToHaveAttributeAsync("target", "_blank");
        if (toque)
        {
            // A altura do layout (offsetHeight): o menu entra com escala (160 ms) e a caixa medida no meio dela sai menor.
            var altura = await pedido.EvaluateAsync<double>("e => e.offsetHeight");
            Assert.True(altura >= 48, $"no toque o item tem 48 px (tem {altura})");
        }

        if (Environment.GetEnvironmentVariable("CDML_CAPTURAS") is { Length: > 0 } pasta)
        {
            Directory.CreateDirectory(pasta);
            await linha.Locator("xpath=ancestor::tr").ScrollIntoViewIfNeededAsync();
            await p.ScreenshotAsync(new() { Path = Path.Combine(pasta, $"whatsapp-na-recepcao-{largura}.png") });
        }

        s.Passo("o clique grava a trilha e a linha mostra o selo (a aba do WhatsApp é fechada: o robô não sai da clínica)");
        var id = await linha.GetAttributeAsync("data-whatsapp-da-linha");
        var abriu = p.Context.WaitForPageAsync(new() { Timeout = 10_000 });
        await pedido.ClickAsync();
        try { await (await abriu).CloseAsync(); }
        catch (TimeoutException) { }
        await Expect(p.Locator($"[data-whatsapp-da-linha='{id}'] [data-whatsapp-enviado=pedido]")).ToBeVisibleAsync(new() { Timeout = 10_000 });
        await s.ConferirAsync($"WhatsApp na recepção em {largura}");
    }

    [FatoDoRoteiro]
    public Task Em_1366() => Provar("1366", 1366, 800, false);

    [FatoDoRoteiro]
    public Task Em_1024() => Provar("1024", 1024, 768, false);

    [FatoDoRoteiro]
    public Task No_tablet_768() => Provar("768", 768, 1024, true);

    [FatoDoRoteiro]
    public Task No_celular_390() => Provar("390", 390, 844, true);
}
