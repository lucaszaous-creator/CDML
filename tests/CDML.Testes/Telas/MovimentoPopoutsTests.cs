using Bunit;
using CDML.Aplicacao.Portas;
using CDML.Web.Contratos;
using CDML.Web.Design;
using CDML.Web.Ligacoes;
using CDML.Web.Moldura;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Fat = CDML.Aplicacao.Faturamento.PermissoesDoFaturamento;
using Fin = CDML.Aplicacao.Financeiro.PermissoesDoFinanceiro;

namespace CDML.Testes.Telas;

/// <summary>
/// Pop-outs, avisos e espera (P1, P3, O1–O10, E1, E2): o movimento é do navegador (cdml-anima-popouts.js) e não se testa
/// aqui; aqui se afirma o que o liga (data-mov, data-abas, data-dica), a acessibilidade (role, aria-*) e as regras que
/// moram no servidor: o prazo real das notificações, o máximo de 3 à vista e a central de avisos com permissão.
/// </summary>
public class MovimentoPopoutsTests : ContextoDasTelas
{
    // ───────── O2 + E1 · notificações ─────────

    [Fact]
    public void Sucesso_sai_sozinho_no_prazo_que_a_linha_mostra_e_para_enquanto_a_pessoa_esta_em_cima()
    {
        var relogio = new RelogioDeTeste();
        using var n = new Notificacoes(relogio);
        n.Sucesso("Recebimento registrado.");
        var id = n.Itens.Single().Id;
        n.Itens.Single().Prazo.Should().Be(Notificacoes.Prazo).And.Be(TimeSpan.FromSeconds(5), "o catálogo E1 aprovou 5 s");

        relogio.Avancar(TimeSpan.FromSeconds(3));
        n.Pausar(id);
        relogio.Avancar(TimeSpan.FromSeconds(30));
        n.Itens.Should().ContainSingle("com o mouse ou o foco em cima, o prazo para");

        n.Retomar(id);
        relogio.Avancar(TimeSpan.FromSeconds(1.9));
        n.Itens.Should().ContainSingle("faltavam 2 s quando parou");
        relogio.Avancar(TimeSpan.FromSeconds(0.2));
        n.Itens.Should().BeEmpty();
    }

    [Fact]
    public void D051_o_mesmo_erro_nao_empilha_duas_vezes()
    {
        using var n = new Notificacoes(new RelogioDeTeste());
        n.Erro("O seu usuário não está ligado a um profissional da clínica.");
        n.Erro("O seu usuário não está ligado a um profissional da clínica.");
        n.Itens.Should().ContainSingle("o erro fica até a pessoa fechar: o segundo igual só repetiria a frase");
        n.Erro("Outra frase.");
        n.Itens.Should().HaveCount(2);
        n.Remover(n.Itens[0].Id);
        n.Erro("O seu usuário não está ligado a um profissional da clínica.");
        n.Itens.Should().HaveCount(2, "fechado, o mesmo erro pode voltar");
    }

    [Fact]
    public void Erro_nao_sai_sozinho_e_a_pilha_mostra_no_maximo_tres_saindo_o_sucesso_mais_velho()
    {
        var relogio = new RelogioDeTeste();
        using var n = new Notificacoes(relogio);
        n.Erro("Guia 155: o número já está na guia 146. Nada foi gravado.");
        n.Sucesso("Guia 153 baixada.");
        n.Sucesso("Guia 154 baixada.");
        n.Sucesso("Guia 156 baixada.");

        n.Visiveis.Should().HaveCount(Notificacoes.MaximoVisiveis);
        n.Itens.Select(x => x.Texto).Should().Equal("Guia 155: o número já está na guia 146. Nada foi gravado.", "Guia 154 baixada.", "Guia 156 baixada.");
        n.Itens[0].Prazo.Should().BeNull();

        relogio.Avancar(TimeSpan.FromMinutes(5));
        n.Itens.Should().ContainSingle().Which.Tipo.Should().Be("erro", "o erro fica até a pessoa fechar");
    }

    [Fact]
    public void Camada_desenha_a_pilha_com_o_prazo_real_e_o_erro_como_alerta()
    {
        var n = Services.GetRequiredService<Notificacoes>();
        var c = RenderComponent<CamadaDeDialogos>();
        NaFila(c, () => { n.Sucesso("Conta lançada."); n.Erro("Não foi possível copiar."); });

        var avisos = c.FindAll("[data-pilha-de-avisos] > .notificacao");
        avisos.Should().HaveCount(2);
        avisos.Should().OnlyContain(a => a.GetAttribute("data-mov") == "aviso");
        avisos[0].GetAttribute("role").Should().Be("status");
        avisos[0].QuerySelector("[data-prazo-ms]")!.GetAttribute("data-prazo-ms").Should().Be("5000");
        avisos[1].GetAttribute("role").Should().Be("alert");
        avisos[1].QuerySelector("[data-prazo-ms]").Should().BeNull("o erro não tem prazo: não some sozinho");
    }

    // ───────── O8 · confirmação ─────────

    [Fact]
    public void Confirmacao_perigosa_comeca_no_Cancelar_e_entra_como_camada_de_modal()
    {
        var c = RenderComponent<CamadaDeDialogos>();
        var dialogos = Services.GetRequiredService<Dialogos>();
        _ = c.InvokeAsync(() => dialogos.ConfirmarAsync("Dar a glosa como perda?", "Não tem volta.", "Dar como perda", perigo: true));

        c.Find(".sobreposto").GetAttribute("data-mov").Should().Be("camada");
        c.Find("[data-mov-caixa]").GetAttribute("data-mov-caixa").Should().Be("modal");
        c.Find("[role=alertdialog]").Should().NotBeNull();
        var cancelar = c.Find("[data-nao]");
        cancelar.TextContent.Trim().Should().Be("Cancelar");
        cancelar.HasAttribute("data-foco").Should().BeTrue("o foco inicial vai para Cancelar, nunca para a ação perigosa");
        c.Find("[data-sim]").ClassList.Should().Contain("botao--perigo");
        NaFila(c, () => dialogos.Responder(false));
    }

    [Fact]
    public void Formulario_lateral_entra_como_camada_lateral()
    {
        var c = RenderComponent<Flutuante>(p => p.Add(x => x.Aberto, true).Add(x => x.Titulo, "Nova conta").Add(x => x.Tipo, "lateral"));
        c.Find(".sobreposto").GetAttribute("data-mov").Should().Be("camada");
        c.Find("[data-mov-caixa]").GetAttribute("data-mov-caixa").Should().Be("lateral");
    }

    // ───────── P1, O4, O10 · pop-outs ─────────

    [Fact]
    public void Popout_e_cartao_da_pessoa_ligam_o_movimento_e_a_ajuda_tem_seta_e_dica()
    {
        var pop = RenderComponent<PopOut>(p => p.Add(x => x.Aberto, true).Add(x => x.Rotulo, "Títulos vencidos"));
        pop.Find(".popout").GetAttribute("data-mov").Should().Be("popout");
        JSInterop.Invocations.Should().NotContain(i => i.Identifier == "cdmlMovimento.abrirPopout", "a entrada começa no navegador, sem ida e volta");

        var cartao = RenderComponent<CartaoDaPessoa>(p => p.Add(x => x.Nome, "Carlos Eduardo Silva").Add(x => x.Aberto, true));
        cartao.Find("[data-iniciais]").TextContent.Should().Be("CS");
        cartao.Find("[data-iniciais]").GetAttribute("aria-expanded").Should().Be("true");
        cartao.Find(".popout").GetAttribute("data-mov").Should().Be("pessoa");
        cartao.Find(".popout").GetAttribute("role").Should().Be("tooltip", "só leitura: nenhuma ação mora no cartão");

        var ajuda = RenderComponent<AjudaDaTela>(p => p.Add(x => x.Tela, "Glosas").Add(x => x.Serve, "Mostra as glosas."));
        var botao = ajuda.Find("[data-ajuda-da-tela]");
        botao.HasAttribute("title").Should().BeFalse("o title saiu: a dica (O5) diz o mesmo, com espera e no foco");
        ajuda.Find($"#{botao.GetAttribute("aria-describedby")}").GetAttribute("role").Should().Be("tooltip");
        botao.Click();
        ajuda.Find("[data-popout-ajuda]").ClassList.Should().Contain("popout--com-seta");
    }

    // ───────── O5 · dica ─────────

    [Fact]
    public void Dica_em_volta_de_selo_e_focavel_e_descreve_o_alvo()
    {
        var d = RenderComponent<Dica>(p => p.Add(x => x.Texto, "Venceu em 08/11/2026").Add(x => x.Focavel, true).AddChildContent("<span class=\"selo\">Vencida</span>"));
        var alvo = d.Find("[data-dica]");
        alvo.GetAttribute("tabindex").Should().Be("0");
        var balao = d.Find($"#{alvo.GetAttribute("aria-describedby")}");
        balao.GetAttribute("role").Should().Be("tooltip");
        balao.TextContent.Should().Be("Venceu em 08/11/2026");
    }

    // ───────── O6 · menu da linha ─────────

    [Fact]
    public void Menu_da_linha_abre_do_botao_separa_a_acao_sem_volta_e_fecha_com_Esc()
    {
        var feito = new List<string>();
        var acoes = new List<AcaoDoMenu>
        {
            new("Registrar pagamento", () => { feito.Add("pagar"); return Task.CompletedTask; }, Chave: "pagar"),
            new("Recusar o pagamento…", () => { feito.Add("recusar"); return Task.CompletedTask; }, SemVolta: true, Chave: "recusar"),
        };
        var m = RenderComponent<MenuDaLinha>(p => p.Add(x => x.Rotulo, "Mais ações da conta").Add(x => x.Acoes, acoes));
        var botao = m.Find("[data-menu-da-linha]");
        botao.GetAttribute("aria-haspopup").Should().Be("menu");
        m.FindAll("[role=menu]").Should().BeEmpty();

        botao.Click();
        var menu = m.Find("[role=menu]");
        menu.GetAttribute("data-mov").Should().Be("menu");
        m.Find("[data-menu-da-linha]").GetAttribute("aria-controls").Should().Be(menu.Id);
        m.FindAll("[role=menuitem]").Select(i => i.TextContent).Should().Equal("Registrar pagamento", "Recusar o pagamento…");
        var perigo = m.Find("[data-sem-volta]");
        perigo.ClassList.Should().Contain("menu-linha__item--perigo");
        perigo.PreviousElementSibling!.TagName.Should().Be("HR", "a ação sem volta fica separada");

        m.Find("[role=menu]").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });
        m.FindAll("[role=menu]").Should().BeEmpty();

        m.Find("[data-menu-da-linha]").Click();
        m.Find("[data-item-do-menu=recusar]").Click();
        feito.Should().Equal("recusar");
        m.FindAll("[role=menu]").Should().BeEmpty("escolher fecha o menu");
    }

    [Fact]
    public void Contas_a_pagar_tem_menu_na_linha_dica_no_selo_cartao_do_credor_e_a_faixa_da_aprovacao()
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo("pagar");
        var t = RenderComponent<CDML.Web.Telas.Financeiro.ContasAPagar>();
        Esperar(t, () => t.FindAll("tbody tr").Count > 0);

        t.FindAll("tbody tr").Should().OnlyContain(l => l.QuerySelectorAll("[data-menu-da-linha]").Length == 1);
        t.FindAll("[data-dica-do-prazo]").Should().NotBeEmpty().And.OnlyContain(d => d.QuerySelector("[role=tooltip]")!.TextContent.Contains("/2026", StringComparison.Ordinal));
        t.FindAll("tbody tr [data-iniciais]").Should().NotBeEmpty();
        t.Find("[data-faixa-acao]").GetAttribute("data-mov").Should().Be("faixa");
        t.Find("[data-faixa-acao] [data-aguardando-aprovacao]").TextContent.Should().Contain("aguarda");
    }

    // ───────── P3 · abas ─────────

    [Fact]
    public void Abas_tem_um_traco_so_e_o_seletor_uma_pilula_so()
    {
        var itens = new List<Aba> { new("a", "Para agir", 3), new("b", "Todas", 5) };
        var abas = RenderComponent<Abas>(p => p.Add(x => x.Itens, itens).Add(x => x.Ativa, "a"));
        abas.Find("[role=tablist]").HasAttribute("data-abas").Should().BeTrue();
        abas.FindAll("[data-abas-marca]").Should().ContainSingle().Which.ClassList.Should().Contain("segmentado__traco");
        abas.Find("[data-abas-marca]").GetAttribute("aria-hidden").Should().Be("true");

        var seletor = RenderComponent<Abas>(p => p.Add(x => x.Itens, itens).Add(x => x.Ativa, "a").Add(x => x.Seletor, true));
        seletor.Find("[data-abas-marca]").ClassList.Should().Contain("segmentado__pilula");
    }

    // ───────── O7 · busca ─────────

    [Fact]
    public void Busca_entra_como_camada_de_paleta_com_os_grupos_marcados()
    {
        var c = RenderComponent<Comando>(p => p.Add(x => x.Aberto, true));
        c.Find(".comando").GetAttribute("data-mov").Should().Be("camada");
        c.Find("[data-mov-caixa]").GetAttribute("data-mov-caixa").Should().Be("paleta");
        c.FindAll("[data-mov-grupo]").Select(g => g.GetAttribute("aria-label")).Should().Equal("Ir para", "Fazer");
    }

    // ───────── O1 · central de avisos ─────────

    [Fact]
    public void Central_mostra_o_numero_abre_do_mais_urgente_ao_menos_e_o_aviso_aberto_sai_da_lista()
    {
        var m = RenderComponent<CentralDeAvisos>();
        Esperar(m, () => m.FindAll("[data-sino-conta]").Count == 1);
        var total = int.Parse(m.Find("[data-sino-conta]").TextContent, System.Globalization.CultureInfo.InvariantCulture);
        m.Find("[data-sino]").GetAttribute("aria-label").Should().Be($"Avisos, {Formato.Quantos(total, "novo", "novos")}");

        m.Find("[data-sino]").Click();
        var painel = m.Find("#central-avisos");
        painel.GetAttribute("data-mov").Should().Be("central");
        painel.GetAttribute("role").Should().Be("dialog");
        var itens = m.FindAll("[data-aviso]");
        itens.Should().HaveCount(total).And.OnlyContain(i => i.GetAttribute("data-mov") == "aviso-item");
        var urgencias = itens.Select(i => i.QuerySelector(".central__ponto")!.ClassName!.Split("--")[^1] switch { "erro" => 0, "atencao" => 1, _ => 2 }).ToList();
        urgencias.Should().BeInAscendingOrder("do mais urgente ao menos");

        m.FindAll("[data-aviso] a")[0].Click();
        m.FindAll("[data-aviso]").Should().HaveCount(total - 1, "o aviso aberto sai da lista (lido nesta sessão)");
        m.Find("[data-sino]").GetAttribute("aria-label").Should().Be(total - 1 == 0 ? "Avisos, nenhum novo" : $"Avisos, {Formato.Quantos(total - 1, "novo", "novos")}");

        m.Find("#central-avisos").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });
        m.FindAll("#central-avisos").Should().BeEmpty();
    }

    [Fact]
    public async Task Avisos_juntam_a_fila_do_Inicio_e_as_contagens_do_menu_so_com_o_que_a_pessoa_pode_abrir()
    {
        var fila = new PainelDoFinanceiro(false, new(0, 0, null, 0, 0, 0, null, 0, 0), null,
        [
            new("info", "Conciliar", "6 linhas do extrato sem par", null, "Conciliar", "conciliacao", 6),
            new("erro", "Vencidas", "2 contas a receber vencidas", 100m, "Cobrar", "receber?situacao=vencido", 2),
        ], new(0, 0, 0, [0, 0], [0, 0], 0, 0, 0), []);
        var contagens = new Dictionary<string, int> { ["glosas"] = 1, ["autorizacoes"] = 0, ["receber"] = 2 };

        var tudo = await new AvisosSobreAsLeituras(new PainelFixo(fila), new ContagensFixas(contagens), new Pessoa(Fin.Ver, Fin.Conciliar, Fat.Ver), new RelogioParado(),
            NullLogger<AvisosSobreAsLeituras>.Instance).LerAsync();
        tudo.Incompleto.Should().BeFalse();
        tudo.Itens.Select(a => a.Href).Should().Equal("receber?situacao=vencido", "faturamento/glosas", "conciliacao");
        tudo.Itens[1].Titulo.Should().Be("1 glosa com prazo de recurso correndo");

        var semConciliar = await new AvisosSobreAsLeituras(new PainelFixo(fila), new ContagensFixas(contagens), new Pessoa(Fin.Ver), new RelogioParado(),
            NullLogger<AvisosSobreAsLeituras>.Instance).LerAsync();
        semConciliar.Itens.Select(a => a.Href).Should().Equal(["receber?situacao=vencido"], "a conciliação pede Conciliar e as glosas pedem o faturamento");

        var quebrado = await new AvisosSobreAsLeituras(new PainelQueFalha(), new ContagensFixas(contagens), new Pessoa(Fin.Ver, Fat.Ver), new RelogioParado(),
            NullLogger<AvisosSobreAsLeituras>.Instance).LerAsync();
        quebrado.Incompleto.Should().BeTrue("a fila não foi lida: a central diz isso em vez de fingir que não há nada");
        quebrado.Itens.Select(a => a.Href).Should().Equal("faturamento/glosas");
    }

    [Fact]
    public void Permissao_das_telas_vem_da_exigencia_da_propria_tela()
    {
        PermissaoDasTelas.PodeAbrir(new Pessoa(Fin.Ver), "pagar?situacao=vencida").Should().BeTrue();
        PermissaoDasTelas.PodeAbrir(new Pessoa(Fin.Ver), "conciliacao").Should().BeFalse();
        PermissaoDasTelas.PodeAbrir(new Pessoa(Fin.Conciliar), "conciliacao").Should().BeTrue();
        PermissaoDasTelas.PodeAbrir(new Pessoa(Fat.Ver), "indicadores").Should().BeTrue("Indicadores aceita o financeiro OU o faturamento");
        PermissaoDasTelas.PodeAbrir(new Pessoa(Fin.Ver), "endereco/que/nao/existe").Should().BeFalse();
    }

    // ───────── fakes ─────────

    private sealed class Pessoa(params string[] pode) : IUsuarioAtual
    {
        public Guid? Id { get; } = Guid.NewGuid();
        public string Nome => "Pessoa Fictícia";
        public bool Pode(string permissao) => pode.Contains(permissao);
    }

    private sealed class PainelFixo(PainelDoFinanceiro p) : IPainelFinanceiro
    {
        public Task<PainelDoFinanceiro> LerAsync(int ano, int mes, CancellationToken ct = default) => Task.FromResult(p);
    }

    private sealed class PainelQueFalha : IPainelFinanceiro
    {
        public Task<PainelDoFinanceiro> LerAsync(int ano, int mes, CancellationToken ct = default) => throw new InvalidOperationException("banco fora do ar");
    }

    private sealed class ContagensFixas(IReadOnlyDictionary<string, int> c) : IContagensDoMenu
    {
        public Task<IReadOnlyDictionary<string, int>> LerAsync(CancellationToken ct = default) => Task.FromResult(c);
    }

}
