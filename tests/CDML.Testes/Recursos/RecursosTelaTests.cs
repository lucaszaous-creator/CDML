using Bunit;
using CDML.Dominio.Recursos;
using CDML.Testes.Telas;
using CDML.Web.Components.Layout;
using CDML.Web.Moldura;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Tela = CDML.Web.Telas.Configuracao.Recursos;

namespace CDML.Testes.Recursos;

/// <summary>
/// Configuração › Recursos na prévia (dados fictícios): abas por área com contagem, interruptor na linha (desligar pede
/// confirmação), o detalhe em pop-out grande com as exceções e a trilha; desligado, o item some do menu e a rota mostra
/// "Recurso desligado pela clínica", na hora.
/// </summary>
public class RecursosTelaTests : ContextoDasTelas
{
    private IRenderedComponent<Tela> Abrir()
    {
        var t = RenderComponent<Tela>();
        Esperar(t, () => t.FindAll("[data-estado=carregando]").Count == 0 && t.FindAll("[data-recurso]").Count > 0);
        return t;
    }

    private static void AbrirRecurso(IRenderedComponent<Tela> t, string chave)
    {
        NaFila(t, () => t.Find($"[data-recurso='{chave}']").Click());
        Esperar(t, () => t.FindAll("[data-detalhe-recurso]").Count == 1);
    }

    private static void Desligar(IRenderedComponent<Tela> t, string chave)
    {
        NaFila(t, () => t.Find($"[data-interruptor='{chave}']").Click());
        Esperar(t, () => t.Find($"[data-interruptor='{chave}']").GetAttribute("aria-checked") == "false");
    }

    private IRenderedComponent<MainLayout> Moldura(string endereco)
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo(endereco);
        return RenderComponent<MainLayout>(p => p.Add(x => x.Body, (RenderFragment)(b => b.AddMarkupContent(0, "<h1 data-corpo>Conteúdo</h1>"))));
    }

    [Fact]
    public void Lista_todos_ligados_com_abas_por_area_e_o_menu_leva_a_tela()
    {
        var t = Abrir();
        t.FindAll("[data-recurso]").Select(b => b.GetAttribute("data-recurso")).Should().BeEquivalentTo(CatalogoDeRecursos.Todos.Select(r => r.Chave));
        // Cada recurso nasce no padrão do catálogo: todos ligados, menos o que liga envio externo (WhatsApp do CRM, 21/11/2026).
        t.FindAll("[data-interruptor]").Select(i => i.GetAttribute("aria-checked") == "true").Should()
            .Equal(t.FindAll("[data-recurso]").Select(b => CatalogoDeRecursos.Achar(b.GetAttribute("data-recurso")!)!.LigadoPorPadrao), "cada um nasce no padrão do catálogo");
        t.Find("[data-abas]").TextContent.Should().Contain("Portal").And.Contain("4", "quatro recursos do portal (o pedido de agendamento, 22/11/2026)");

        NaFila(t, () => t.FindAll("[role=tab]").First(b => b.TextContent.Contains("Portal", StringComparison.Ordinal)).Click());
        Esperar(t, () => t.FindAll("[data-recurso]").Count == 4);
        MenuDoSistema.Todos.Should().Contain(i => i.Href == "configuracao/recursos" && i.Rotulo == "O que a clínica usa");
    }

    [Fact]
    public void Desligar_pede_confirmacao_e_a_rota_mostra_recurso_desligado_e_o_menu_perde_o_item()
    {
        var perguntas = ResponderSimATudo();
        var antes = Moldura("recados");
        antes.FindAll("[data-corpo]").Should().HaveCount(1);
        antes.Markup.Should().Contain("href=\"recados\"");

        var t = Abrir();
        Desligar(t, CatalogoDeRecursos.RecadosInternos);
        perguntas.Should().ContainSingle(p => p.StartsWith("Desligar Recados internos", StringComparison.Ordinal));

        var m = Moldura("recados");
        Esperar(m, () => m.FindAll("[data-recurso-desligado]").Count == 1);
        m.Find("[data-recurso-desligado]").TextContent.Should().Contain("Recurso desligado pela clínica");
        m.FindAll("[data-corpo]").Should().BeEmpty("no lugar da tela, o aviso (sem erro)");
        m.Markup.Should().NotContain("href=\"recados\"", "o item some do menu");

        // Ligar de novo volta a herdar o padrão (sem confirmação) e a tela volta.
        NaFila(t, () => t.Find($"[data-interruptor='{CatalogoDeRecursos.RecadosInternos}']").Click());
        Esperar(t, () => t.Find($"[data-interruptor='{CatalogoDeRecursos.RecadosInternos}']").GetAttribute("aria-checked") == "true");
        perguntas.Should().HaveCount(1, "ligar não pergunta");
        var depois = Moldura("recados");
        Esperar(depois, () => depois.FindAll("[data-corpo]").Count == 1);
    }

    /// <summary>Ajuste do QA de Design (21/11): o pop-out confirma cada mudança gravada com "Salvo às hh:mm" (a gravação é na hora).</summary>
    [Fact]
    public void O_detalhe_confirma_salvo_as_horas_depois_de_cada_mudanca()
    {
        ResponderSimATudo();
        var t = Abrir();
        AbrirRecurso(t, CatalogoDeRecursos.LeituraDoBoleto);
        t.FindAll("[data-salvo]").Should().BeEmpty("antes de mudar, nada de \"Salvo\"");
        NaFila(t, () => t.Find("#rc-1-Production-desligado").Click());
        Esperar(t, () => t.FindAll("[data-salvo]").Count == 1);
        t.Find("[data-salvo]").TextContent.Should().Contain("Salvo às").And.MatchRegex(@"\d{2}:\d{2}");
    }

    [Fact]
    public void O_detalhe_mostra_excecoes_por_perfil_e_usuario_e_a_trilha_com_o_motivo()
    {
        ResponderSimATudo();
        var t = Abrir();
        AbrirRecurso(t, CatalogoDeRecursos.LeituraDoBoleto);
        t.Find("[data-flutuante=recurso]").ClassList.Should().Contain("modal--detalhe", "detalhe em pop-out grande");
        t.FindAll("[data-escopo=perfil] [role=radiogroup]").Should().NotBeEmpty("uma escolha por perfil");
        t.FindAll("[data-escopo=usuario]").Should().HaveCount(1);
        t.Find("#rc-motivo").Input("Banco trocou o padrão do boleto");
        NaFila(t, () => t.Find("#rc-1-Production-desligado").Click());
        Esperar(t, () => t.FindAll("[data-trilha-recurso] li").Count == 1);
        t.Find("[data-trilha-recurso] li").TextContent.Should().Contain("Produção: herda → desligado").And.Contain("Banco trocou o padrão do boleto");

        // Contas a pagar (v84): a Nova conta abre, e "Mais detalhes" vem sem o campo do boleto.
        Services.GetRequiredService<NavigationManager>().NavigateTo("pagar?acao=lancar");
        var pagar = RenderComponent<CDML.Web.Telas.Financeiro.ContasAPagar>();
        Esperar(pagar, () => pagar.FindAll("#nc-desc").Count == 1);
        pagar.FindAll("#l-boleto").Should().BeEmpty("a leitura do boleto está desligada");
    }

    [Fact]
    public void Com_a_busca_de_pacientes_desligada_o_Ctrl_K_busca_so_telas_e_acoes()
    {
        ResponderSimATudo();
        var t = Abrir();
        Desligar(t, CatalogoDeRecursos.BuscaDePacientesNoComando);
        var comando = RenderComponent<Comando>(p => p.Add(c => c.Aberto, true));
        Esperar(comando, () => comando.FindAll("input[placeholder]").Count == 1
            && comando.Find("input[placeholder]").GetAttribute("placeholder") == "Ir para uma tela ou fazer uma ação…");
    }

    /// <summary>
    /// v98, liberar aos poucos: a lista diz "Para quem" está ligado; no pop-out, Recolher (com confirmação) deixa para ninguém e
    /// Para todos volta a todos, na hora e na trilha. Prova negativa: "Liberar para o perfil" sem perfil escolhido não grava nada.
    /// </summary>
    [Fact]
    public void Liberar_aos_poucos_recolhe_e_libera_para_todos_e_sem_perfil_nao_grava()
    {
        var perguntas = ResponderSimATudo();
        var t = Abrir();
        t.FindAll("[data-para-quem]").Should().HaveCount(CatalogoDeRecursos.Todos.Count, "uma coluna \"Para quem\" por recurso");
        AbrirRecurso(t, CatalogoDeRecursos.LeituraDoBoleto);
        t.Find("[data-alcance]").TextContent.Should().StartWith("Todos");

        NaFila(t, () => t.Find("[data-liberar=perfil]").Click());
        Esperar(t, () => t.FindAll("[data-falha]").Count == 1);
        t.Find("[data-falha]").TextContent.Should().Contain("Escolha o perfil");
        t.FindAll("[data-trilha-recurso] li").Should().BeEmpty("sem perfil, nada gravou");

        NaFila(t, () => t.Find("[data-liberar=recolher]").Click());
        Esperar(t, () => t.Find("[data-alcance]").TextContent == "Ninguém");
        perguntas.Should().Contain(p => p.StartsWith("Desligar Leitura do boleto para todos", StringComparison.Ordinal), "recolher pede confirmação");
        t.Find("[data-trilha-recurso] li").TextContent.Should().Contain("Produção: herda → desligado").And.Contain("Recolher: ninguém vê");
        t.Find($"[data-para-quem='{CatalogoDeRecursos.LeituraDoBoleto}']").TextContent.Should().Be("Ninguém");

        NaFila(t, () => t.Find("[data-liberar=todos]").Click());
        Esperar(t, () => t.Find("[data-alcance]").TextContent.StartsWith("Todos", StringComparison.Ordinal));
        perguntas.Should().Contain(p => p.StartsWith("Ligar Leitura do boleto para todos", StringComparison.Ordinal), "para todos também pede confirmação");
        t.FindAll("[data-trilha-recurso] li").Should().HaveCount(2);
    }
}
