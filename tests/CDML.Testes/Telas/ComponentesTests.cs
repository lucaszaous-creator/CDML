using Bunit;
using CDML.Web.Design;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace CDML.Testes.Telas;

/// <summary>Os componentes base fazem o que prometem, um de cada vez.</summary>
public class ComponentesTests : ContextoDasTelas
{
    [Fact]
    public void Valor_desenha_moeda_inteiro_e_centavos_e_pinta_so_com_o_sinal_escrito()
    {
        var entrada = RenderComponent<Valor>(p => p.Add(x => x.Quantia, 16924.18m).Add(x => x.ComSinal, true));
        entrada.Find(".valor").ClassList.Should().Contain("valor--entrada");
        entrada.Find(".valor__sinal").TextContent.Should().Be("+");
        entrada.Find(".valor__int").TextContent.Should().Be("16.924");
        entrada.Find(".valor__cent").TextContent.Should().Be(",18");

        var semSinal = RenderComponent<Valor>(p => p.Add(x => x.Quantia, 500m));
        semSinal.FindAll(".valor__sinal").Should().BeEmpty();
        semSinal.Find(".valor").ClassList.Should().NotContain("valor--entrada", "positivo sem sinal escrito não ganha cor");
    }

    [Fact]
    public void Desde_quando_mostra_o_dia_quando_nao_foi_hoje()
    {
        var agora = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.FromHours(-3));
        CDML.Web.Design.Formato.HoraOuDia(agora.AddHours(-2), agora).Should().Be("10:00");
        CDML.Web.Design.Formato.HoraOuDia(new DateTimeOffset(2026, 11, 19, 22, 6, 0, TimeSpan.FromHours(-3)), agora).Should().Be("19/11 às 22:06", "D078: caixa aberto ontem não parece de hoje");
    }

    [Fact]
    public void Botao_desligado_mostra_o_motivo_escrito_e_o_liga_ao_leitor_de_tela()
    {
        var botao = RenderComponent<Botao>(p => p
            .Add(x => x.Desabilitado, true)
            .Add(x => x.Dica, "Só o profissional de saúde emite documento.")
            .AddChildContent("Novo documento"));
        var motivo = botao.Find("[data-motivo-do-botao]");
        motivo.TextContent.Should().Be("Só o profissional de saúde emite documento.", "avaliação v41: no toque o title não aparece");
        botao.Find("button").GetAttribute("aria-describedby").Should().Be(motivo.Id);

        var mudo = RenderComponent<Botao>(p => p.Add(x => x.Desabilitado, true).Add(x => x.Dica, "Motivo").Add(x => x.MotivoVisivel, false).AddChildContent("Chamar"));
        mudo.FindAll("[data-motivo-do-botao]").Should().BeEmpty("a tela que já diz o motivo desliga a linha");
        var ligado = RenderComponent<Botao>(p => p.Add(x => x.Dica, "Atalho").AddChildContent("Agendar"));
        ligado.FindAll("[data-motivo-do-botao]").Should().BeEmpty("botão ligado não tem motivo");
    }

    [Fact]
    public async Task Botao_ocupado_nao_aceita_o_segundo_clique()
    {
        var cliques = 0;
        var trava = new TaskCompletionSource();
        var botao = RenderComponent<Botao>(p => p
            .Add(x => x.Tipo, "principal")
            .Add(x => x.OnClick, EventCallback.Factory.Create(this, async () => { cliques++; await trava.Task; }))
            .AddChildContent("Registrar"));

        var primeiro = botao.Find("button").ClickAsync(new());
        botao.Find("button").GetAttribute("aria-disabled").Should().Be("true", "enquanto grava, o botão fica ocupado (aria-disabled, sem perder o foco; lição 37)");
        botao.Find("button").HasAttribute("disabled").Should().BeFalse("disabled tiraria o foco do botão e o Esc do pop-out não teria para onde voltar");
        await botao.InvokeAsync(() => botao.Instance.GetType());
        botao.Find("button").HasAttribute("aria-busy").Should().BeTrue();
        trava.SetResult();
        await primeiro;
        cliques.Should().Be(1);
        botao.Find("button").HasAttribute("aria-disabled").Should().BeFalse();
    }

    [Fact]
    public void Campo_com_erro_liga_a_frase_ao_controle_para_o_leitor_de_tela()
    {
        var campo = RenderComponent<CampoTexto>(p => p.Add(x => x.Rotulo, "Descrição").Add(x => x.Id, "d").Add(x => x.Erro, "Escreva o que está sendo pago.").Add(x => x.Dica, "Como aparece na nota."));

        campo.Find("label").GetAttribute("for").Should().Be("d");
        campo.Find("input").GetAttribute("aria-describedby").Should().Be("d-erro d-dica");
        campo.Find("input").GetAttribute("aria-invalid").Should().Be("true");
        campo.Find("#d-erro").TextContent.Should().Contain("Escreva o que está sendo pago.");
    }

    [Fact]
    public void Campo_de_dinheiro_le_o_digitado_e_avisa_quando_nao_entende()
    {
        decimal? lido = 1m;
        var campo = RenderComponent<CampoDinheiro>(p => p.Add(x => x.Rotulo, "Valor").Add(x => x.Id, "v").Add(x => x.ValorChanged, (decimal? v) => lido = v));

        campo.Find("input").Change("1.234,5");
        lido.Should().Be(1234.50m);
        campo.Find("input").GetAttribute("value").Should().Be("1.234,50");

        campo.Find("input").Change("doze");
        lido.Should().BeNull();
        campo.Find(".erro-msg").TextContent.Should().Contain("Escreva como 1.234,56");
    }

    [Fact]
    public void Campo_de_dinheiro_diz_se_nao_leu_para_a_tela_nao_confundir_com_vazio()
    {
        bool? naoLeu = null;
        var campo = RenderComponent<CampoDinheiro>(p => p.Add(x => x.Rotulo, "Valor").Add(x => x.Id, "v").Add(x => x.NaoLeuChanged, (bool b) => naoLeu = b));

        campo.Find("input").Change("abc");
        naoLeu.Should().BeTrue("v93: \"abc\" na célula de preço não pode virar \"Tirar o preço?\"");
        campo.Find("input").Change("");
        naoLeu.Should().BeFalse("vazio é vazio: aí sim a tela pergunta se tira o preço");
        campo.Find("input").Change("150,00");
        naoLeu.Should().BeFalse();
    }

    [Fact]
    public void Painel_lateral_fecha_com_Esc_e_dialogo_de_confirmacao_nao()
    {
        var fechou = 0;
        var lateral = RenderComponent<Flutuante>(p => p.Add(x => x.Aberto, true).Add(x => x.Titulo, "Registrar").Add(x => x.OnFechar, () => fechou++));
        lateral.Find(".sobreposto").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });
        fechou.Should().Be(1);
        lateral.Find("section").GetAttribute("role").Should().Be("dialog");

        var dialogo = RenderComponent<Flutuante>(p => p.Add(x => x.Aberto, true).Add(x => x.Tipo, "modal modal--dialogo").Add(x => x.Titulo, "Confirmar").Add(x => x.OnFechar, () => fechou++));
        dialogo.Find(".sobreposto").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });
        fechou.Should().Be(1, "a confirmação exige uma escolha");
        dialogo.Find("section").GetAttribute("role").Should().Be("alertdialog");
    }

    /// <summary>
    /// v93 (robô das mudanças, Nova guia): quem hospeda pode tirar o pop-out da tela (<c>@if</c>) em vez de passar Aberto falso. Antes,
    /// o foco só voltava ao botão que abriu quando Aberto virava falso; tirado da tela, nunca voltava. Fechar e depois sair não devolve duas vezes.
    /// </summary>
    [Fact]
    public void Flutuante_tirado_da_tela_ainda_aberto_devolve_o_foco_uma_vez()
    {
        int Devolvidos() => JSInterop.Invocations.Count(i => i.Identifier == "cdml.devolverFoco");

        RenderComponent<Flutuante>(p => p.Add(x => x.Aberto, true).Add(x => x.Titulo, "Nova guia"));
        Devolvidos().Should().Be(0);
        DisposeComponents();
        Devolvidos().Should().Be(1, "o pop-out saiu da tela aberto: o foco volta ao botão que o abriu");

        var fechado = RenderComponent<Flutuante>(p => p.Add(x => x.Aberto, true).Add(x => x.Titulo, "Novo convênio"));
        fechado.SetParametersAndRender(p => p.Add(x => x.Aberto, false));
        Devolvidos().Should().Be(2);
        DisposeComponents();
        Devolvidos().Should().Be(2, "já fechado, sair da tela não devolve de novo");
    }

    /// <summary>
    /// v93 (robô das mudanças, filtro "Tipo" das Guias em 1366): o menu do chip perto da borda direita saía da janela (rolagem de lado).
    /// Ao abrir, a tela pede ao cdml.js para alinhá-lo pela direita se não couber; uma vez por abertura.
    /// </summary>
    [Fact]
    public void Menu_do_chip_pede_o_alinhamento_ao_abrir_uma_vez_por_abertura()
    {
        int Alinhados() => JSInterop.Invocations.Count(i => i.Identifier == "cdml.alinharMenu");
        var menu = RenderComponent<MenuDeChip>(p => p.Add(x => x.Filtro, true).Add(x => x.Id, "filtro-g-tipo").Add(x => x.Rotulo, "Tipo")
            .Add(x => x.Opcoes, new List<Opcao> { new("consulta", "Consulta"), new("sadt", "SP/SADT") }));
        Alinhados().Should().Be(0);

        menu.Find("button[data-menu-chip]").Click();
        Alinhados().Should().Be(1);
        menu.Render();
        Alinhados().Should().Be(1, "o menu já aberto não se realinha a cada desenho");

        menu.Find("[data-menu-fora]").Click();
        menu.Find("button[data-menu-chip]").Click();
        Alinhados().Should().Be(2, "cada abertura confere de novo");
    }

    /// <summary>
    /// v94 (robô das mudanças, "Quem lançou" em Entradas e saídas, 1366): o menu do chip abre com o foco dentro (na lista); se o
    /// foco ficou no gatilho, o Esc fecha do mesmo jeito e o foco fica no chip. Prova negativa: antes, o Esc no gatilho não fazia nada.
    /// </summary>
    [Fact]
    public void Menu_do_chip_abre_com_o_foco_dentro_e_o_esc_fecha_mesmo_no_gatilho()
    {
        int Focos() => JSInterop.Invocations.Count(i => i.Identifier.EndsWith("focus", StringComparison.OrdinalIgnoreCase));
        var menu = RenderComponent<MenuDeChip>(p => p.Add(x => x.Filtro, true).Add(x => x.Id, "filtro-es-quem").Add(x => x.Rotulo, "Quem lançou")
            .Add(x => x.Opcoes, new List<Opcao> { new("ana", "Ana"), new("bia", "Bia") }));
        var gatilho = () => menu.Find("button[data-menu-chip]");

        gatilho().Click();
        menu.FindAll("[role=listbox]").Should().ContainSingle();
        var aoAbrir = Focos();
        aoAbrir.Should().BeGreaterThan(0, "ao abrir, o foco vai para a lista (dentro do menu)");

        menu.Find("[role=listbox]").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });
        menu.FindAll("[role=listbox]").Should().BeEmpty("o Esc na lista fecha");
        Focos().Should().BeGreaterThan(aoAbrir, "e o foco volta ao chip");

        gatilho().Click();
        var antes = Focos();
        gatilho().KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });
        menu.FindAll("[role=listbox]").Should().BeEmpty("com o foco ainda no gatilho, o Esc fecha do mesmo jeito");
        Focos().Should().BeGreaterThan(antes, "e o foco fica no chip");
        gatilho().GetAttribute("aria-expanded").Should().Be("false");
    }

    /// <summary>v94: o Esc dado fora do pop-out aberto (foco que ficou atrás dele) chega ao pop-out de cima; quem decide é ele.</summary>
    [Fact]
    public void No_navegador_o_esc_fora_do_pop_out_aberto_chega_a_ele()
    {
        var raiz = new DirectoryInfo(AppContext.BaseDirectory);
        while (raiz is not null && !File.Exists(Path.Combine(raiz.FullName, "CDML.sln"))) raiz = raiz.Parent;
        var js = File.ReadAllText(Path.Combine(raiz!.FullName, "src", "CDML.Web", "wwwroot", "js", "cdml.js"));
        js.Should().Contain("function sobrepostoDeCima()")
            .And.Contain("if (!topo || topo.contains(e.target)) return;")
            .And.Contain("ev.cdmlRepassado = true;", "o Esc repassado não é repassado de novo");
    }

    /// <summary>
    /// v95.1 (QA de Serviços e preços): no computador o menu "Mostrar" de um chip abria invisível. A faixa de filtros não rola
    /// (overflow visível), mas o menu aberto aumentava o scrollWidth; a máscara do "há mais" entrava e cortava o próprio menu.
    /// A máscara só vale para a faixa que rola de verdade.
    /// </summary>
    [Fact]
    public void No_navegador_a_mascara_de_ha_mais_so_vale_para_faixa_que_rola()
    {
        var raiz = new DirectoryInfo(AppContext.BaseDirectory);
        while (raiz is not null && !File.Exists(Path.Combine(raiz.FullName, "CDML.sln"))) raiz = raiz.Parent;
        var js = File.ReadAllText(Path.Combine(raiz!.FullName, "src", "CDML.Web", "wwwroot", "js", "cdml.js"));
        var marcar = js[js.IndexOf("function marcar(el)", StringComparison.Ordinal)..];
        marcar = marcar[..marcar.IndexOf("var antes", StringComparison.Ordinal)];
        marcar.Should().Contain("getComputedStyle(el).overflowX")
            .And.Contain("ox !== 'visible' && ox !== 'clip'", "faixa que não rola não ganha máscara, senão corta o menu aberto dentro dela");
    }

    /// <summary>
    /// v96 (robô das mudanças, /receber em 768): a ajuda "?" que acabou de abrir só leva o foco ao "?" se ele está livre; se a
    /// pessoa já tocou em outro botão (que abriu um pop-out), o foco é dele e o Esc volta para ele.
    /// </summary>
    [Fact]
    public void No_navegador_a_ajuda_so_leva_o_foco_se_ele_esta_livre()
    {
        var raiz = new DirectoryInfo(AppContext.BaseDirectory);
        while (raiz is not null && !File.Exists(Path.Combine(raiz.FullName, "CDML.sln"))) raiz = raiz.Parent;
        var js = File.ReadAllText(Path.Combine(raiz!.FullName, "src", "CDML.Web", "wwwroot", "js", "cdml.js"));
        js.Should().Contain("focarSeLivre: function (el, dono)").And.Contain("if (livre) el.focus();");
    }

    /// <summary>
    /// v98, foco completo do pop-out (lição 38): quem abriu é o foco da hora do desenho, como antes; o controle ACIONADO é só a
    /// reserva para quando outro componente puxou o foco DEPOIS da ação (ou o foco ficou na página). A camada de "clique fora" e o
    /// véu apagam a reserva. O comportamento no navegador está no robô FocoDoPopoutTests; aqui, a guarda de que a regra não some.
    /// </summary>
    [Fact]
    public void No_navegador_o_pop_out_volta_a_quem_foi_acionado_so_quando_o_foco_foi_puxado()
    {
        var raiz = new DirectoryInfo(AppContext.BaseDirectory);
        while (raiz is not null && !File.Exists(Path.Combine(raiz.FullName, "CDML.sln"))) raiz = raiz.Parent;
        var js = File.ReadAllText(Path.Combine(raiz!.FullName, "src", "CDML.Web", "wwwroot", "js", "cdml.js"));
        js.Should().Contain("ultimoFoco = quemAbriu(caixa);", "o pop-out pergunta quem abriu")
            .And.Contain("if (!r || r === agora", "no caso normal (o foco ainda em quem foi acionado) nada muda")
            .And.Contain("return semFoco || focoNo > acionadoNo ? r : agora;", "a reserva só vale com o foco puxado depois da ação")
            .And.Contain("!alvo.matches('.popout-fora, .veu, [aria-hidden=true]')", "o clique fora e o véu não viram quem abriu");
    }

    [Fact]
    public async Task Confirmacao_responde_sim_ou_nao_e_cancelar_e_sempre_nao()
    {
        var camada = RenderComponent<CamadaDeDialogos>();
        var dialogos = Services.GetRequiredService<Dialogos>();

        Task<bool> sim = null!;
        await camada.InvokeAsync(() => { sim = dialogos.ConfirmarAsync("Pagar", "Registrar R$ 10,00?", "Registrar"); });
        camada.WaitForElement("[data-sim]").Click();
        (await sim).Should().BeTrue();

        Task<bool> nao = null!;
        await camada.InvokeAsync(() => { nao = dialogos.ConfirmarAsync("Pagar", "Registrar?"); });
        camada.WaitForElement("[data-nao]").Click();
        (await nao).Should().BeFalse();
        // A resposta solta a tarefa e o redesenho da camada vem em seguida, por conta própria: espera o diálogo sair.
        Esperar(camada, () => camada.FindAll("[role=alertdialog]").Count == 0);
        camada.FindAll("[role=alertdialog]").Should().BeEmpty();
    }

    [Fact]
    public void Estados_vazio_e_falha_tem_caras_diferentes()
    {
        var vazio = RenderComponent<EstadoVazio>(p => p.Add(x => x.Titulo, "Nada").Add(x => x.Texto, "Sem lançamentos."));
        var falha = RenderComponent<FalhaAoCarregar>(p => p.Add(x => x.Titulo, "Falha").Add(x => x.Quando, new DateTimeOffset(2026, 11, 12, 9, 41, 0, TimeSpan.FromHours(-3))));

        vazio.Find("div").ClassList.Should().Contain("vazio");
        vazio.FindAll("[role=alert]").Should().BeEmpty();
        falha.Find("div").ClassList.Should().Contain("falha");
        falha.Find("[role=alert]").TextContent.Should().Contain("Nenhum lançamento foi alterado").And.Contain("12/11/2026 às 09:41");
    }

    [Fact]
    public void Valor_que_conta_chama_a_contagem_so_na_primeira_vez_e_muda_parado_sem_acao()
    {
        var v = RenderComponent<Valor>(p => p.Add(x => x.Quantia, 1234.56m).Add(x => x.Contar, true).Add(x => x.Chave, "painel-recebido"));
        v.Find(".valor__int").TextContent.Should().Be("1.234", "o servidor já escreve o valor final");

        var contar = JSInterop.Invocations.Where(i => i.Identifier == "cdmlAnima.numeros.contar").ToList();
        contar.Should().ContainSingle("D1: conta ao chegar, uma vez");
        contar[0].Arguments.Skip(1).Should().Equal(1234.56d, "painel-recebido");

        v.SetParametersAndRender(p => p.Add(x => x.Quantia, 1500m));
        v.Find(".valor__int").TextContent.Should().Be("1.500");
        JSInterop.Invocations.Count(i => i.Identifier == "cdmlAnima.numeros.contar").Should().Be(1, "trocar de filtro ou período não conta de novo");
        JSInterop.Invocations.Should().NotContain(i => i.Identifier == "cdmlAnima.numeros.mudar", "sem ação, o número muda parado");
    }

    [Fact]
    public void Valor_que_muda_com_uma_acao_gira_os_digitos_e_mostra_o_que_ela_somou()
    {
        var acao = new AcaoNoTotal();
        var v = RenderComponent<Valor>(p => p.Add(x => x.Quantia, 889.55m).Add(x => x.Acao, acao).Add(x => x.ComDelta, true));

        acao = acao.Depois(54.92m);
        v.SetParametersAndRender(p => p.Add(x => x.Quantia, 944.47m).Add(x => x.Acao, acao));
        var mudar = JSInterop.Invocations.Single(i => i.Identifier == "cdmlAnima.numeros.mudar");
        var antes = (string[][])mudar.Arguments[1]!;
        antes.Select(x => string.Join('=', x)).Should().Contain(["valor__int=889", "valor__cent=,55"], "o odômetro parte dos dígitos de antes");
        mudar.Arguments[2].Should().Be($"+ {Formato.Dinheiro(54.92m)}", "D3: o valor vem da ação, escrito pela tela");
        v.Find(".valor__int").TextContent.Should().Be("944", "o texto do servidor já é o final");

        // a mesma ação não gira de novo: um filtro depois dela muda o número parado
        v.SetParametersAndRender(p => p.Add(x => x.Quantia, 10m).Add(x => x.Acao, acao));
        JSInterop.Invocations.Count(i => i.Identifier == "cdmlAnima.numeros.mudar").Should().Be(1);

        // sem ComDelta (ou ação que não soma: estorno, glosa) gira sem o "+ R$"
        var semDelta = RenderComponent<Valor>(p => p.Add(x => x.Quantia, 100m));
        semDelta.SetParametersAndRender(p => p.Add(x => x.Quantia, 90m).Add(x => x.Acao, new AcaoNoTotal().Depois(20m)));
        JSInterop.Invocations.Where(i => i.Identifier == "cdmlAnima.numeros.mudar").Last().Arguments[2].Should().BeNull();
    }

    [Fact]
    public void Valor_que_nao_conta_nao_chama_a_camada()
    {
        RenderComponent<Valor>(p => p.Add(x => x.Quantia, 10m));
        JSInterop.Invocations.Should().NotContain(i => i.Identifier.StartsWith("cdmlAnima.numeros", StringComparison.Ordinal));
    }

    [Fact]
    public void Valor_no_numero_do_indicador_conta_sem_pedir_e_no_apoio_nao()
    {
        RenderComponent<Indicador>(p => p.Add(x => x.Rotulo, "Recebido")
            .Add(x => x.ChildContent, (RenderFragment)(b => { b.OpenComponent<Valor>(0); b.AddAttribute(1, nameof(Valor.Quantia), 300m); b.CloseComponent(); }))
            .Add(x => x.ApoioRico, (RenderFragment)(b => { b.OpenComponent<Valor>(0); b.AddAttribute(1, nameof(Valor.Quantia), 50m); b.CloseComponent(); })));
        JSInterop.Invocations.Where(i => i.Identifier == "cdmlAnima.numeros.contar").Select(i => i.Arguments[1])
            .Should().Equal([300d], "D1 vale para todo número de destaque da faixa, não para o apoio");
    }

    [Fact]
    public void Contagem_gira_so_quando_muda_com_uma_acao()
    {
        var c = RenderComponent<Contagem>(p => p.Add(x => x.Quantidade, 1234));
        c.Find(".contagem__n").TextContent.Should().Be("1.234");
        c.SetParametersAndRender(p => p.Add(x => x.Quantidade, 7));
        JSInterop.Invocations.Should().NotContain(i => i.Identifier == "cdmlAnima.numeros.mudar", "filtro: muda parado");

        c.SetParametersAndRender(p => p.Add(x => x.Quantidade, 8).Add(x => x.Acao, new AcaoNoTotal().Depois()));
        var mudar = JSInterop.Invocations.Single(i => i.Identifier == "cdmlAnima.numeros.mudar");
        ((string[][])mudar.Arguments[1]!).Should().ContainSingle().Which.Should().Equal("contagem__n", "7");
        c.Find(".contagem__n").TextContent.Should().Be("8");
    }

    [Fact]
    public void Medidor_com_marca_desenha_o_traco_onde_deveria_estar()
    {
        var m = RenderComponent<Medidor>(p => p.Add(x => x.Percentual, 45).Add(x => x.Marca, 63).Add(x => x.Rotulo, "Real 45 dias, combinado 63"));
        m.Find(".medidor").ClassList.Should().Contain("medidor--marca");
        m.Find(".medidor__parte").GetAttribute("style").Should().Be("--v: 45%");
        m.Find("[data-medidor-marca]").GetAttribute("style").Should().Be("--m: 63%");
        m.Find(".medidor").GetAttribute("aria-label").Should().Be("Real 45 dias, combinado 63", "o traço não é lido: o rótulo diz os números");

        RenderComponent<Medidor>(p => p.Add(x => x.Percentual, 10).Add(x => x.Rotulo, "x")).FindAll("[data-medidor-marca]").Should().BeEmpty();
        RenderComponent<Medidor>(p => p.Add(x => x.Percentual, 10).Add(x => x.Marca, 140).Add(x => x.Rotulo, "x")).Find("[data-medidor-marca]").GetAttribute("style").Should().Be("--m: 100%");
    }

    [Fact]
    public void Estado_vazio_com_icone_do_assunto_e_sem_icone_como_antes()
    {
        var com = RenderComponent<EstadoVazio>(p => p.Add(x => x.Titulo, "Nenhuma conversa ainda").Add(x => x.Texto, "Comece uma conversa com a equipe.").Add(x => x.Icone, "sino"));
        com.Find("[data-vazio-icone]").GetAttribute("data-vazio-icone").Should().Be("sino");
        com.Find("[data-vazio-icone]").GetAttribute("aria-hidden").Should().Be("true", "o ícone é enfeite do título, não lido");
        var sem = RenderComponent<EstadoVazio>(p => p.Add(x => x.Titulo, "Nada").Add(x => x.Texto, "Sem itens."));
        sem.FindAll("[data-vazio-icone]").Should().BeEmpty();
    }

    [Fact]
    public void Estado_vazio_leva_a_marca_da_tela_sem_quebrar()
    {
        // v95.2 (produção, 30/11): a tela de regras de repasse passava data-sem-regras e o componente, sem lugar para ele, derrubava a tela.
        var vazio = RenderComponent<EstadoVazio>(p => p.Add(x => x.Titulo, "Nada").Add(x => x.Texto, "Sem itens.").AddUnmatched("data-sem-regras", true));
        vazio.Find(".vazio").HasAttribute("data-sem-regras").Should().BeTrue();
        vazio.Find(".vazio").GetAttribute("data-estado").Should().Be("vazio", "a marca da tela não troca a do componente");
    }
}
