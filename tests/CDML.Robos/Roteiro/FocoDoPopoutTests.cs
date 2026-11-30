using System.Text.RegularExpressions;
using CDML.Robos.Apoio;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace CDML.Robos.Roteiro;

/// <summary>
/// v98, foco completo do pop-out (lição 38; robô das mudanças #298 e #302). O pop-out devolve o foco a quem a pessoa ACIONOU,
/// mesmo quando outro componente puxa o foco entre o clique e o desenho; no caso normal nada muda; o clique fora continua
/// fechando. Pelo caminho real (menu), com espera por marcador (o foco dentro da janela) antes de cada Esc, nunca por tempo.
/// </summary>
public sealed class FocoDoPopoutTests(AmbienteDosRobos ambiente) : RoboBase(ambiente)
{
    private static async Task FocoDentroAsync(ILocator janela)
    {
        await Expect(janela).ToBeVisibleAsync(new() { Timeout = 10_000 });
        await Expect(janela.Locator(":focus")).ToHaveCountAsync(1, new() { Timeout = 10_000 });
    }

    [FatoDoRoteiro]
    public Task Receber_no_tablet_o_Esc_volta_a_Importar_notas_mesmo_com_o_foco_puxado() => RodarAsync("Roteiro · foco do pop-out (/receber)", async s =>
    {
        var p = s.Pagina;
        s.Passo("prévia: ver como Master; menu Financeiro › Contas a receber");
        await s.IrParaAsync("/previa/ver-como?perfil=master");
        await Menu.IrAsync(s, "Financeiro", "Contas a receber");
        await Expect(p).ToHaveURLAsync(new Regex("/receber"), new() { Timeout = 15_000 });
        var importar = p.Locator("[data-acao=importar-notas]").First;
        await Expect(importar).ToBeVisibleAsync(new() { Timeout = 15_000 });
        var janela = p.Locator("[data-flutuante=importar-notas]");

        s.Passo("o \"?\" puxa o foco logo depois do clique em Importar notas (a corrida que o CI achou)");
        await p.EvaluateAsync("() => document.querySelector('[data-acao=importar-notas]').addEventListener('click', " +
                              "() => setTimeout(() => document.querySelector('[data-ajuda-da-tela]')?.focus(), 0), { once: true })");
        await importar.ClickAsync();
        await FocoDentroAsync(janela);
        await p.Keyboard.PressAsync("Escape");
        await Expect(janela).ToHaveCountAsync(0, new() { Timeout = 10_000 });
        await Expect(importar).ToBeFocusedAsync(new() { Timeout = 5_000 });

        s.Passo("sem corrida, pelo teclado: Enter abre, Esc fecha, o foco volta ao mesmo botão");
        await importar.FocusAsync();
        await p.Keyboard.PressAsync("Enter");
        await FocoDentroAsync(janela);
        await p.Keyboard.PressAsync("Escape");
        await Expect(janela).ToHaveCountAsync(0, new() { Timeout = 10_000 });
        await Expect(importar).ToBeFocusedAsync(new() { Timeout = 5_000 });

        s.Passo("o clique fora (no véu) continua fechando");
        await importar.ClickAsync();
        await FocoDentroAsync(janela);
        await p.Locator(".sobreposto > .veu").First.ClickAsync(new() { Position = new() { X = 4, Y = 4 } });
        await Expect(janela).ToHaveCountAsync(0, new() { Timeout = 10_000 });
        await s.ConferirAsync("foco do pop-out em /receber");
    }, largura: 768, altura: 1024, toque: true);

    [FatoDoRoteiro]
    public Task Recepcao_Encaixe_e_Agendar_um_pop_out_so_e_o_Esc_volta_a_Agendar() => RodarAsync("Roteiro · foco do pop-out (/recepcao)", async s =>
    {
        var p = s.Pagina;
        s.Passo("prévia: ver como Master; menu Recepção › Recepção do dia");
        await s.IrParaAsync("/previa/ver-como?perfil=master");
        await Menu.IrAsync(s, "Recepção", "Recepção do dia");
        var encaixe = p.Locator("[data-acoes-da-pagina] [data-acao=encaixe]").First;
        var agendar = p.Locator("[data-acoes-da-pagina] [data-acao=agendar]").First;
        await Expect(agendar).ToBeVisibleAsync(new() { Timeout = 15_000 });
        var abertos = p.Locator(".sobreposto [role=dialog]");

        s.Passo("Encaixar paciente, Esc; de novo, e fecha pelo X (a sequência do CI #302)");
        await encaixe.ClickAsync();
        await FocoDentroAsync(abertos.First);
        await p.Keyboard.PressAsync("Escape");
        await Expect(abertos).ToHaveCountAsync(0, new() { Timeout = 10_000 });
        await Expect(encaixe).ToBeFocusedAsync(new() { Timeout = 5_000 });
        await encaixe.ClickAsync();
        await FocoDentroAsync(abertos.First);
        await abertos.First.Locator(".flutua__fechar button").ClickAsync();
        await Expect(abertos).ToHaveCountAsync(0, new() { Timeout = 10_000 });

        s.Passo("Agendar: um pop-out só; Esc devolve o foco a Agendar");
        await agendar.ClickAsync();
        await FocoDentroAsync(abertos.First);
        await Expect(abertos).ToHaveCountAsync(1);
        await p.Keyboard.PressAsync("Escape");
        await Expect(abertos).ToHaveCountAsync(0, new() { Timeout = 10_000 });
        await Expect(agendar).ToBeFocusedAsync(new() { Timeout = 5_000 });
        await s.ConferirAsync("foco do pop-out em /recepcao");
    }, largura: 1366, altura: 800);
}
