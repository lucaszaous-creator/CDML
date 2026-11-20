using System.Reflection;
using Bunit;
using CDML.Aplicacao.Acesso;
using CDML.Aplicacao.Portas;
using CDML.Dominio.Acesso;
using CDML.Web.Components.Layout;
using CDML.Web.Contratos;
using CDML.Web.Entrada.Sessao;
using CDML.Web.Moldura;
using CDML.Web.Previa;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;

namespace CDML.Testes.Telas;

/// <summary>
/// O que cada perfil vê, com as permissões de partida de verdade (as mesmas da preparação do acesso): o menu exato, o
/// Ctrl K, o sino e o Início. Tudo sai da permissão; nenhum teste aqui, nem o código, olha o NOME do perfil para decidir.
/// </summary>
public class AcessoPorPerfilTests : ContextoDasTelas
{
    private static readonly CatalogoDePermissoes Catalogo = new(CatalogoDePermissoes.AssembliesDoSistema()
        .Concat([typeof(PerfisDoSistema).Assembly, typeof(Perfil).Assembly, typeof(CDML.Web.RegistroDasTelas).Assembly]).Distinct());

    /// <summary>Quem entrou com o perfil: só as permissões de partida dele (o Master, todas).</summary>
    private sealed class PessoaDoPerfil(string perfil) : IUsuarioAtual
    {
        private readonly HashSet<string> _permissoes = perfil == Perfil.NomeMaster
            ? Catalogo.Codigos.ToHashSet(StringComparer.Ordinal)
            : PerfisDoSistema.PermissoesDePartida(PerfisDoSistema.DePartida.Single(p => p.Nome == perfil).Partida, Catalogo).ToHashSet(StringComparer.Ordinal);

        public Guid? Id { get; } = Guid.NewGuid();
        public string Nome => "Pessoa Fictícia";
        public bool Pode(string permissao) => _permissoes.Contains(permissao);
    }

    private static readonly string[] Faturamento = ["Painel do faturamento", "Guias", "Autorizações", "Auditoria e lotes", "Demonstrativos", "Glosas e recursos"];
    private static readonly string[] Financeiro = ["Contas a receber", "Contas a pagar", "Contas recorrentes", "Conciliação", "Previsão de caixa", "Fluxo e resultado", "Repasses", "Estoque", "Notas fiscais", "Fechamento do mês", "DMED"];

    private const string Recepcao = " | Recepção: Recepção do dia, Agenda, Orçamentos, Recados e pendências, Retenção, Pacientes, Caixa do balcão, Exames em parceria, Salas e painel";
    private const string Consultorio = " | Consultório: Meu dia, Minha agenda, Triagem, Procedimentos, Documentos, Conferir documento";

    /// <summary>A recepção confere o papel que chega (atestado, receita) pelo código, sem ver o prontuário.</summary>
    private const string ConferirNaRecepcao = " | Consultório: Conferir documento";

    /// <summary>A gestão lê quem abriu o prontuário (LGPD), sem ler o prontuário.</summary>
    private const string Gestao = " | Gestão: Quem leu o prontuário";

    /// <summary>Quem RECEBE recado (profissional, faturamento, financeiro, gerência) tem a porta "Recados" no Início; a recepção, não (ela tem Recados e pendências).</summary>
    private const string InicioComRecados = "Início: Início, Recados";

    /// <summary>O menu de cada perfil, módulo a módulo. O profissional vê a própria agenda no módulo Consultório, nunca dentro da Recepção.</summary>
    public static TheoryData<string, string> Perfis() => new()
    {
        { "Master", InicioComRecados + Recepcao + Consultorio + " | Particular: Caixa do dia, Pacotes, Régua de cobrança | Financeiro: " + string.Join(", ", Financeiro)
            + " | Faturamento: " + string.Join(", ", Faturamento) + Gestao + " | Análise: Indicadores, Relatórios"
            + " | Cadastros: Primeira configuração, Convênios e preços, Tabela do particular, Profissionais da clínica, Especialidades e exames, Cadastros, Usuários e acessos, Integrações, Importar planilhas, Exportar os dados" },
        // O Gerente configura o financeiro (15/11/2026): vê a Primeira configuração e as Integrações (só PIX, feriados e dados da clínica).
        { "Gerente", InicioComRecados + Recepcao + Consultorio + " | Particular: Caixa do dia, Pacotes, Régua de cobrança | Financeiro: " + string.Join(", ", Financeiro)
            + " | Faturamento: " + string.Join(", ", Faturamento) + Gestao + " | Análise: Indicadores, Relatórios"
            + " | Cadastros: Primeira configuração, Convênios e preços, Tabela do particular, Profissionais da clínica, Especialidades e exames, Cadastros, Integrações, Importar planilhas, Exportar os dados" },
        { "Financeiro", InicioComRecados + " | Particular: Caixa do dia, Pacotes, Régua de cobrança | Financeiro: " + string.Join(", ", Financeiro)
            + " | Faturamento: " + string.Join(", ", Faturamento) + " | Análise: Indicadores, Relatórios | Cadastros: Convênios e preços, Tabela do particular, Profissionais da clínica, Cadastros, Exportar os dados" },
        // "Gerência configura" (16/11/2026): especialidades e tipos são da gerência; a recepção não vê o módulo Cadastros.
        // Relatórios para todos, cada perfil só com os seus: a recepção sem dinheiro, o profissional só os próprios (AcessoAosRelatorios).
        { "Recepção", InicioComRecados + Recepcao + ConferirNaRecepcao + " | Particular: Pacotes | Análise: Relatórios" },
        { "Profissional", InicioComRecados + Consultorio + " | Análise: Relatórios" },
        // A enfermagem só tria (16/11 em diante: a triagem antes do consultório).
        { "Enfermagem", InicioComRecados + " | Consultório: Triagem, Procedimentos" },
        { "Painel de chamada", "Início: Início" },
    };

    private PessoaDoPerfil Entrar(string perfil)
    {
        var pessoa = new PessoaDoPerfil(perfil);
        Services.AddScoped<IUsuarioAtual>(_ => pessoa);
        return pessoa;
    }

    private static string Menu(IReadOnlyList<GrupoDoMenu> grupos) =>
        string.Join(" | ", grupos.Select(g => $"{g.Titulo}: {string.Join(", ", g.Itens.Select(i => i.Rotulo))}"));

    [Theory]
    [MemberData(nameof(Perfis))]
    public void Cada_perfil_ve_exatamente_o_menu_dele_na_sidebar_e_no_Ctrl_K(string perfil, string menuEsperado)
    {
        var pessoa = Entrar(perfil);

        Menu(MenuDoSistema.VisiveisPara(pessoa)).Should().Be(menuEsperado);

        var m = RenderComponent<MainLayout>(p => p.Add(x => x.Body, (RenderFragment)(b => b.AddMarkupContent(0, "<h1>Conteúdo</h1>"))));
        m.FindAll(".nav__secao").Select(t => t.GetAttribute("data-secao"))
            .Should().Equal(MenuDoSistema.VisiveisPara(pessoa).Select(g => g.Titulo), "a sidebar mostra só os módulos que sobram");
        m.FindAll(".nav__secao-cab:not(.nav__secao-cab--solto) .nav__secao-nome").Select(t => t.TextContent)
            .Where(nome => MenuDoSistema.ItensSoltos(MenuDoSistema.VisiveisPara(pessoa).Single(g => g.Titulo == nome)).Count > 0).Should().BeEmpty(
                "grupo de um item só, ou com item do mesmo nome, vira item solto: nenhum cabeçalho repete o item (pedido do dono, 17/11/2026)");

        JSInterop.Setup<string>("cdml.menu.alternar").SetResult(PreferenciaDoMenu.Recolhido);
        NaFila(m, () => m.Find("[data-alternar-menu]").Click());
        foreach (var voo in m.FindAll(".nav__voo"))
        {
            var titulo = voo.QuerySelector(".nav__voo-titulo")!.TextContent;
            var itens = voo.QuerySelectorAll(".nav__item > span:first-of-type").Select(i => i.TextContent).ToList();
            itens.Count.Should().BeGreaterThan(1, $"recolhida, o pop-out de «{titulo}» só existe com mais de um item");
            itens.Should().NotContain(titulo, "o pop-out não repete o nome do grupo num item");
        }

        m.FindAll("a.nav__secao-cab--solto").Should().OnlyContain(a => !string.IsNullOrEmpty(a.GetAttribute("title")), "recolhido, o item solto tem só a dica com o nome");
        JSInterop.Setup<string>("cdml.menu.alternar").SetResult(PreferenciaDoMenu.Aberto);
        NaFila(m, () => m.Find("[data-alternar-menu]").Click());
        NaFila(m, () => m.Find(".comando-gatilho").Click());
        var noComando = m.FindAll(".comando__item").Select(i => i.TextContent).ToList();
        noComando.Should().BeSubsetOf(MenuDoSistema.Todos.Select(i => i.Rotulo).Concat(MenuDoSistema.Acoes.Select(a => a.Rotulo)));
        noComando.Where(r => MenuDoSistema.Todos.Any(i => i.Rotulo == r))
            .Should().BeEquivalentTo(MenuDoSistema.VisiveisPara(pessoa).SelectMany(g => g.Itens).Where(i => !i.Fase2).Select(i => i.Rotulo), "Ctrl K é o mesmo menu");
        foreach (var acao in MenuDoSistema.Acoes.Where(a => noComando.Contains(a.Rotulo)))
            pessoa.Pode(acao.Permissao!).Should().BeTrue($"«{acao.Rotulo}» só aparece para quem pode fazê-la");
    }

    [Fact]
    public async Task Recepcao_nao_ve_nenhum_valor_no_Inicio_no_sino_nem_no_Ctrl_K()
    {
        var pessoa = Entrar("Recepção");

        // Início: não desenha o painel financeiro; segue para o início dela (a tela da recepção, quando existir).
        var inicio = RenderComponent<Inicio>();
        inicio.FindAll("[data-destaque], [data-destaque-particular], [data-fila], .valor").Should().BeEmpty();
        inicio.Markup.Should().NotContain("R$");
        Services.GetRequiredService<NavigationManager>().Uri.Should().EndWith("/" + InicioDaPessoa.Destino(pessoa));
        InicioDaPessoa.Destino(p => pessoa.Pode(p) || p == InicioDaPessoa.PermissaoDaRecepcao, _ => true)
            .Should().Be(InicioDaPessoa.Recepcao, "com a tela e a permissão da recepção (que a frente dela declara), é para lá que ela vai");

        // Sino: as fontes da prévia têm avisos de dinheiro e de guia; nenhum chega a ela. Só os da recepção, sem valor.
        var avisos = (await Services.GetRequiredService<IAvisosDaCentral>().LerAsync());
        avisos.Itens.Should().OnlyContain(a => a.Href.StartsWith("recepcao", StringComparison.Ordinal), "só pendências da recepção (confirmar, carteirinha)");
        avisos.Itens.Should().OnlyContain(a => !(a.Titulo + a.Apoio).Contains("R$", StringComparison.Ordinal));

        // Ctrl K: só o Início; nenhuma ação de dinheiro.
        var m = RenderComponent<MainLayout>(p => p.Add(x => x.Body, (RenderFragment)(b => b.AddMarkupContent(0, "<h1>Conteúdo</h1>"))));
        NaFila(m, () => m.Find(".comando-gatilho").Click());
        m.FindAll(".comando__item").Select(i => i.TextContent).Should().Equal("Início", "Recados", "Recepção do dia", "Agenda", "Orçamentos", "Recados e pendências", "Retenção", "Pacientes", "Caixa do balcão", "Exames em parceria", "Salas e painel", "Conferir documento", "Pacotes", "Relatórios");
        m.Find(".comando").TextContent.Should().NotContain("R$");
    }

    /// <summary>
    /// A exceção do balcão (decisão do dono, 15/11/2026), com precisão: a recepção vê dinheiro em DOIS lugares e só neles — o
    /// valor da cobrança que ela está fazendo (receber no balcão) e os recebimentos que ELA fez HOJE (o caixa do balcão, para
    /// conferir e reimprimir). Nunca saldo, esperado, diferença, total do dia, outro dia, o recebimento de outra pessoa, título,
    /// indicador nem relatório. Fora dessas duas portas, continua sem R$ (Início, sino, Ctrl K, fila do dia, agenda, pacientes).
    /// </summary>
    [Fact]
    public async Task Recepcao_ve_dinheiro_so_na_cobranca_dela_e_nos_recebimentos_dela_de_hoje()
    {
        var pessoa = Entrar("Recepção");

        // O que a recepção lê do motor não tem campo de saldo, esperado nem diferença (a conferência é de outro contrato, do financeiro).
        string[] proibidos = ["Saldo", "Esperado", "Diferenca", "TotalDoDia", "Titulo"];
        foreach (var tipo in new[] { typeof(CDML.Aplicacao.Recepcao.CobrancaNoBalcao), typeof(CDML.Aplicacao.Recepcao.TurnoNoBalcao), typeof(CDML.Aplicacao.Recepcao.RecebimentoDoTurno),
                     typeof(CDML.Aplicacao.Recepcao.GavetaDoBalcao), typeof(CDML.Aplicacao.Recepcao.ComprovanteDoBalcao) })
            tipo.GetProperties().Select(p => p.Name).Should().NotContain(n => proibidos.Any(x => n.Contains(x, StringComparison.Ordinal)), $"{tipo.Name} é lido pela recepção");

        // O caixa do balcão: só os recebimentos DELA de hoje (na prévia, o de Otávio; o de Irene foi ontem, por outra pessoa). Os
        // números do topo não têm R$; cada R$ da página é o valor de um recebimento dela.
        var caixa = RenderComponent<CDML.Web.Telas.Recepcao.TelaDoCaixaDoBalcao>();
        Esperar(caixa, () => caixa.FindAll("tr[data-linha]").Count > 0);
        caixa.FindAll("tr[data-linha]").Select(l => l.TextContent).Should().ContainSingle().Which.Should().Contain("Otávio Rezende Lima");
        caixa.Markup.Should().NotContain("Irene").And.NotContain("Esperado").And.NotContain("Saldo").And.NotContain("Diferença");
        caixa.FindAll("[data-numero]").Select(n => n.TextContent).Should().NotContain(t => t.Contains("R$", StringComparison.Ordinal));
        caixa.FindAll("[data-valor]").Should().HaveCount(1, "o único R$ é o do recebimento dela, na linha");
        NaFila(caixa, () => caixa.Find("[data-acao=fechar]").Click());
        Esperar(caixa, () => caixa.FindAll("[data-contagem-cega]").Count == 1);
        caixa.Find(".modal").QuerySelectorAll("[data-valor]").Should().BeEmpty("o fechamento é cego: ela conta sem ver o esperado (só os campos para digitar)");
        caixa.Find(".modal").QuerySelectorAll("input:not([data-mais-acoes])").Should().HaveCount(4, "dinheiro, PIX, débito e crédito");

        // Receber: o valor DESTA cobrança, preenchido da tabela; sem campo de desconto nem de valor (permissões do gerente).
        var marta = (await Services.GetRequiredService<IAgendaNaTela>().FilaAsync(Services.GetRequiredService<IRelogio>().Hoje))
            .Itens.Single(a => a.Paciente == "Marta Coelho Dias");
        var receber = RenderComponent<CDML.Web.Telas.Recepcao.ReceberNoBalcao>(p => p.Add(x => x.AgendamentoId, marta.AgendamentoId));
        Esperar(receber, () => receber.FindAll("[data-valor-da-tabela]").Count == 1);
        receber.Find("[data-valor-da-tabela]").TextContent.Should().Contain("350,00");
        receber.FindAll("#rb-desconto, #rb-valor").Should().BeEmpty("desconto e valor fora da tabela só com a permissão própria");
        pessoa.Pode(CDML.Aplicacao.Recepcao.PermissoesDaRecepcao.DarDesconto).Should().BeFalse();
    }

    [Fact]
    public async Task O_sino_do_Master_tem_avisos_de_dinheiro_e_o_da_recepcao_nao_a_mesma_fonte()
    {
        Entrar("Master");
        (await Services.GetRequiredService<IAvisosDaCentral>().LerAsync()).Itens.Should().NotBeEmpty("a prévia tem pendências: o filtro é que esvazia o sino da recepção");
    }

    [Fact]
    public async Task Profissional_nao_ve_recepcao_nem_financas_e_o_inicio_dele_e_a_propria_agenda()
    {
        var pessoa = Entrar("Profissional");

        MenuDoSistema.VisiveisPara(pessoa).Select(g => g.Titulo).Should().Equal("Início", "Consultório", "Análise");
        InicioDaPessoa.Destino(pessoa.Pode, _ => true).Should().Be(InicioDaPessoa.MeuDia, "quem atende começa pelo Meu dia (pedido do dono, 17/11/2026), nunca numa tela vazia");
        InicioDaPessoa.Destino(p => p == InicioDaPessoa.PermissaoDaPropriaAgenda, _ => true).Should().Be(InicioDaPessoa.MinhaAgenda);

        // O sino do profissional: só o que a recepção pede a ELE (recados e documentos), com o número e nunca o assunto (LGPD).
        var avisos = (await Services.GetRequiredService<IAvisosDaCentral>().LerAsync()).Itens;
        avisos.Should().NotBeEmpty("a prévia tem recados e documentos pedidos à Dra. Lívia");
        avisos.Should().OnlyContain(a => a.Href.StartsWith("recados", StringComparison.Ordinal));
        avisos.Should().OnlyContain(a => !(a.Titulo + a.Apoio).Contains("remédio", StringComparison.OrdinalIgnoreCase) && !(a.Titulo + a.Apoio).Contains("perícia", StringComparison.OrdinalIgnoreCase),
            "o aviso leva só a contagem, nunca o assunto do recado");
    }

    [Fact]
    public void Inicio_de_cada_perfil_segue_as_permissoes_na_ordem()
    {
        InicioDaPessoa.Destino(_ => true, _ => true).Should().Be(InicioDaPessoa.Painel, "Master e Gerente veem o painel do Início");
        InicioDaPessoa.Destino(p => p == CDML.Aplicacao.Faturamento.PermissoesDoFaturamento.Ver, _ => true).Should().Be(InicioDaPessoa.PainelDoFaturamento);
        InicioDaPessoa.Destino(p => p == InicioDaPessoa.PermissaoDaRecepcao, _ => true).Should().Be(InicioDaPessoa.Recepcao);
        InicioDaPessoa.Destino(p => p == InicioDaPessoa.PermissaoDoPainel, _ => true).Should().Be(InicioDaPessoa.PainelDeChamada, "a conta da TV abre direto no painel");
        InicioDaPessoa.Destino(p => p == InicioDaPessoa.PermissaoDaRecepcao, h => h != InicioDaPessoa.Recepcao).Should().Be(InicioDaPessoa.MinhaConta, "tela que ainda não existe não é destino");
        InicioDaPessoa.Destino(_ => false, _ => true).Should().Be(InicioDaPessoa.MinhaConta);
        InicioDaPessoa.Destino(new PessoaDoPerfil("Gerente")).Should().Be(InicioDaPessoa.Painel);
        InicioDaPessoa.Destino(new PessoaDoPerfil("Financeiro")).Should().Be(InicioDaPessoa.Painel);
    }

    [Fact]
    public void Quem_ve_o_financeiro_tem_o_painel_no_proprio_Inicio()
    {
        Entrar("Gerente");
        var inicio = RenderComponent<Inicio>();
        Esperar(inicio, () => inicio.FindAll("[data-destaque-particular]").Count == 1);
        Services.GetRequiredService<NavigationManager>().Uri.Should().Be("http://localhost/", "o painel é desenhado no lugar, sem trocar o endereço");
    }

    /// <summary>
    /// A barreira por endereço vale para TODA rota (achadas por reflexão: tela nova entra sozinha): ou a tela exige
    /// permissão, ou está na lista curta das que toda sessão abre (a entrada, a própria conta, os recados e o Início, que
    /// por sua vez só mostra o painel a quem tem Financeiro.Ver).
    /// </summary>
    [Fact]
    public void Toda_rota_exige_permissao_salvo_as_portas_que_toda_sessao_abre()
    {
        string[] livres = ["/", "/minha-conta", "/acesso-negado", "/nao-encontrada", "/Error"];
        var rotas = typeof(CDML.Web.RegistroDasTelas).Assembly.GetTypes()
            .Where(t => typeof(IComponent).IsAssignableFrom(t))
            .SelectMany(t => t.GetCustomAttributes<RouteAttribute>().Select(r => (Tipo: t, r.Template)))
            .ToList();
        rotas.Should().HaveCountGreaterThan(20);

        foreach (var (tipo, rota) in rotas)
        {
            var exige = tipo.GetCustomAttributes<ExigePermissaoAttribute>().Any();
            var anonima = tipo.GetCustomAttribute<AllowAnonymousAttribute>() is not null;
            // A entrada da equipe e o portal do paciente: o portal confere a SESSÃO DO PACIENTE em cada página (PaginaDoPortal).
            var daEntrada = rota.StartsWith("/entrar", StringComparison.Ordinal) || rota == "/portal" || rota.StartsWith("/portal/", StringComparison.Ordinal);
            (exige || livres.Contains(rota) || (daEntrada && anonima)).Should().BeTrue($"{tipo.Name} ({rota}) precisa de [ExigePermissao] ou de entrar na lista das livres");
            foreach (var p in tipo.GetCustomAttributes<ExigePermissaoAttribute>().SelectMany(a => a.Permissao.Split(ExigePermissaoAttribute.Ou)))
                Catalogo.Existe(p).Should().BeTrue($"{tipo.Name} exige {p}, que precisa estar declarada");
        }

        typeof(CDML.Web.Telas.Financeiro.Painel).GetCustomAttributes<RouteAttribute>().Should().BeEmpty("o painel financeiro não tem endereço próprio: só o Início o desenha, a quem pode");
    }

    [Fact]
    public void Na_previa_ver_como_recepcao_fecha_a_barreira_das_telas_e_o_Master_abre_tudo()
    {
        var verComo = Services.GetRequiredService<VerComoNaPrevia>();
        var usuario = Services.GetRequiredService<IUsuarioAtual>();   // o da prévia
        usuario.Pode(CDML.Aplicacao.Financeiro.PermissoesDoFinanceiro.Ver).Should().BeTrue("sem escolha, a prévia continua como a gestora fictícia");

        verComo.Escolher(UsuarioDaPrevia.IdFixo, "recepcao").Should().BeTrue();
        usuario.Pode(CDML.Aplicacao.Financeiro.PermissoesDoFinanceiro.Ver).Should().BeFalse();
        MenuDoSistema.VisiveisPara(usuario).Select(g => g.Titulo).Should().Equal("Início", "Recepção", "Consultório", "Particular", "Análise");
        Services.GetRequiredService<ILimiteDePermissoes>().Permite(UsuarioDaPrevia.IdFixo, CDML.Aplicacao.Financeiro.PermissoesDoFinanceiro.Ver)
            .Should().BeFalse("a barreira por endereço consulta o mesmo teto");

        verComo.Escolher(UsuarioDaPrevia.IdFixo, "inexistente").Should().BeFalse();
        verComo.Atual(UsuarioDaPrevia.IdFixo).Nome.Should().Be("Recepção", "código desconhecido não muda nada");
        verComo.Escolher(UsuarioDaPrevia.IdFixo, "master").Should().BeTrue();
        usuario.Pode(CDML.Aplicacao.Financeiro.PermissoesDoFinanceiro.Ver).Should().BeTrue();
        VerComoNaPrevia.Perfis.Select(p => p.Nome).Should().Equal("Master", "Gerente", "Financeiro", "Recepção", "Profissional", "Enfermagem", "Painel de chamada");
    }

    [Fact]
    public void Fora_da_previa_o_ver_como_nao_existe()
    {
        using var semPrevia = new ContextoDasTelas(previa: false);
        semPrevia.Services.GetService<VerComoNaPrevia>().Should().BeNull();
        semPrevia.Services.GetService<ILimiteDePermissoes>().Should().BeNull("em produção nada limita as permissões por cima");
    }

    [Fact]
    public void Os_atalhos_G_sao_unicos_e_cada_um_leva_a_uma_tela_de_verdade()
    {
        var comAtalho = MenuDoSistema.Todos.Where(i => i.Atalho is not null).ToList();
        comAtalho.Select(i => i.Atalho).Should().OnlyHaveUniqueItems("a mesma letra não pode levar a duas telas");
        comAtalho.Should().OnlyContain(i => !i.Fase2 && !i.EmConstrucao);
        MenuDoSistema.Todos.Single(i => i.Href == "recepcao").TeclasDoAtalho.Should().Be("G R");
    }
}
