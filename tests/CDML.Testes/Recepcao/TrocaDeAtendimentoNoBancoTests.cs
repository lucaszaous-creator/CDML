using CDML.Aplicacao.Analise.Relatorios;
using CDML.Aplicacao.Cadastros.Especialidades;
using CDML.Aplicacao.Faturamento;
using CDML.Aplicacao.Financeiro;
using CDML.Aplicacao.Financeiro.Particular;
using CDML.Aplicacao.Recepcao;
using CDML.Dominio.Cadastros;
using CDML.Dominio.Financeiro;
using CDML.Dominio.Recepcao;
using CDML.Testes.Financeiro.Apoio;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace CDML.Testes.Recepcao;

/// <summary>
/// v100 (cliente, 01/12/2026): "marcou com preventivo e é sem; mudar a consulta e o valor". Num PostgreSQL de verdade, com dados
/// fictícios. Hoje é quinta, 12/11/2026. Os tipos: "Consulta com preventivo" (40 min, R$ 250) e "Consulta sem preventivo" (30 min,
/// R$ 180); o repasse fixo é R$ 60 na com e R$ 40 na sem.
/// </summary>
public class TrocaDeAtendimentoNoBancoTests
{
    internal static readonly DateOnly Hoje = new(2026, 11, 12);

    internal static readonly string[] DaRecepcao =
    [
        PermissoesDaRecepcao.Ver, PermissoesDaRecepcao.CadastrarPaciente, PermissoesDaRecepcao.Agendar, PermissoesDaRecepcao.RegistrarChegada,
        PermissoesDaRecepcao.ConfigurarAgenda, PermissoesDaRecepcao.ReceberNoBalcao, PermissoesDaRecepcao.AbrirFecharCaixaDoBalcao,
    ];

    internal sealed record Cenario(AmbienteComBanco A, Guid Profissional, Guid Paciente, Guid Outro, Guid Com, Guid Sem, Guid Gaveta);

    internal static async Task<Cenario> CenarioAsync()
    {
        var a = await AmbienteComBanco.CriarAsync(Hoje);
        await a.PlanoInicialAsync();
        var gaveta = await a.ContaAsync("Gaveta da recepção", TipoDeContaFinanceira.CaixaFisico, 100m);
        var banco = await a.ContaAsync("Banco · conta movimento");
        await a.EspecialidadesDoCatalogoAsync();
        var quemRecebe = await a.ContraparteAsync("Dra. Exemplo da Troca", TipoDeContraparte.Profissional);
        var prof = (await a.Servico<IServicoDeCadastrosDoFaturamento>().CriarProfissionalAsync(
            new DadosDoProfissional("Dra. Exemplo da Troca", "CRM", "654311", "SP", "225125", "Ginecologia", quemRecebe))).Valor;
        a.Usuario.Entrar("Renata Gestora", [.. UsuarioFalso.TodasAsPermissoes, PermissoesDoParticular.ConfigurarTabelaDoParticular, PermissoesDasEspecialidades.Configurar,
            .. DaRecepcao]);
        var marcacao = a.Servico<IServicoDaMarcacao>();
        var com = (await marcacao.CriarTipoAsync(new DadosDoTipoDeAtendimento("Consulta com preventivo", TipoDeAgendamento.Consulta, 40, null, null, null))).Valor;
        var sem = (await marcacao.CriarTipoAsync(new DadosDoTipoDeAtendimento("Consulta sem preventivo", TipoDeAgendamento.Consulta, 30, null, null, null))).Valor;
        var tabela = a.Servico<IServicoDaTabelaDoParticular>();
        foreach (var (descricao, valor, tipo) in new[] { ("Consulta com preventivo", 250m, com), ("Consulta sem preventivo", 180m, sem) })
        {
            var r = await tabela.IncluirPrecoAsync(new NovoPrecoDoParticular(TipoDeAgendamento.Consulta, null, null, descricao, valor, new DateOnly(2026, 1, 1), TipoDeAtendimentoId: tipo));
            r.Sucesso.Should().BeTrue(r.Mensagem);
        }

        (await tabela.DefinirContasAsync(banco, banco, await a.CategoriaAsync("1.01"))).Sucesso.Should().BeTrue();
        var turnos = Enumerable.Range(1, 5).Select(d => new TurnoInformado((DayOfWeek)d, new TimeOnly(8, 0), new TimeOnly(17, 0), null, null)).ToList();
        (await a.Servico<IServicoDaAgenda>().DefinirGradeAsync(new DadosDaGrade(prof, 30, turnos, null, null))).Sucesso.Should().BeTrue();
        var pacientes = a.Servico<IServicoDePacientes>();
        var paciente = (await pacientes.CadastrarAsync(new DadosDoPaciente("Paciente Exemplo da Troca", null, new DateOnly(1985, 3, 2),
            RecepcaoNoBancoTests.Cpf("518237471"), SexoDoPaciente.Feminino, "(11) 90000-0071", null, null, null, false, false, false, null, null, null, null, null, null))).Valor;
        var outro = (await pacientes.CadastrarAsync(new DadosDoPaciente("Outra Paciente Exemplo", null, new DateOnly(1990, 6, 9),
            RecepcaoNoBancoTests.Cpf("518237472"), SexoDoPaciente.Feminino, "(11) 90000-0072", null, null, null, false, false, false, null, null, null, null, null, null))).Valor;
        a.Usuario.Entrar("Joana Recepção", DaRecepcao, Guid.NewGuid());
        return new Cenario(a, prof, paciente, outro, com, sem, gaveta);
    }

    internal static async Task<Guid> MarcarAsync(Cenario c, DateOnly dia, int hora, int minuto, Guid tipo, Guid? paciente = null)
    {
        // O horário de hoje é marcado na véspera (o relógio do teste não tem hora do dia).
        c.A.Relogio.Hoje = Hoje.AddDays(-1);
        var r = await c.A.Servico<IServicoDaAgenda>().MarcarAsync(new DadosDoAgendamento(paciente ?? c.Paciente, c.Profissional, dia, new TimeOnly(hora, minuto),
            TipoDeAgendamento.Consulta, null, TipoDeAtendimentoId: tipo));
        c.A.Relogio.Hoje = Hoje;
        r.Sucesso.Should().BeTrue(r.Mensagem);
        return r.Valor!.AgendamentoId;
    }

    internal static async Task ChegarEPagarAsync(Cenario c, Guid ag, decimal valor)
    {
        (await c.A.Servico<IServicoDoAtendimento>().RegistrarChegadaAsync(ag, new ConferenciaDaChegada("(11) 90000-0071", null, null))).Sucesso.Should().BeTrue();
        var pago = await c.A.Servico<IServicoDoBalcao>().ReceberAsync(new PagamentoNoBalcao(ag, null, 0m, null, [new ParteInformada(FormaNoBalcao.Dinheiro, valor)], false, Guid.NewGuid()));
        pago.Sucesso.Should().BeTrue(pago.Mensagem);
    }

    internal static Task<Titulo> ContaAsync(AmbienteComBanco a, Guid ag)
    {
        var chave = ServicoDoBalcao.ChaveDoAtendimento(ag);
        return a.Banco().Set<Titulo>().AsNoTracking().Include(t => t.Parcelas).SingleAsync(t => t.ChaveDeOrigem == chave);
    }

    internal static Task<List<RegistroDeAuditoria>> TrilhaAsync(AmbienteComBanco a, string acao) =>
        a.Banco().Set<RegistroDeAuditoria>().AsNoTracking().Where(r => r.Acao == acao).ToListAsync();

    [FatoComBanco]
    public async Task Sem_pagamento_a_conta_prevista_vai_ao_valor_novo_com_trilha_e_a_previa_mostra_de_e_para()
    {
        var c = await CenarioAsync();
        await using var a = c.A;
        var ag = await MarcarAsync(c, Hoje.AddDays(1), 9, 0, c.Com);
        (await ContaAsync(a, ag)).ValorTotal.Should().Be(250m);
        var troca = a.Servico<IServicoDaTrocaDeAtendimento>();

        var tela = (await troca.PrepararAsync(ag))!;
        tela.AtendimentoAtual.Should().Be("Consulta com preventivo");
        tela.ValorAtual.Should().Be(250m);
        tela.Opcoes.Should().ContainSingle(o => o.TipoId == c.Sem).Which.Preco.Should().Be(180m);
        tela.Opcoes.Should().NotContain(o => o.TipoId == c.Com, "o atual não entra na lista");
        tela.BloqueioDoAjuste.Should().NotBeNull("a recepção não ajusta valor de partida");

        var previa = (await troca.PreverTrocaAsync(ag, c.Sem)).Valor!;
        (previa.De, previa.Para, previa.ValorDe, previa.ValorPara, previa.Pago, previa.ADevolver).Should().Be(("Consulta com preventivo", "Consulta sem preventivo", 250m, 180m, 0m, 0m));
        (await ContaAsync(a, ag)).ValorTotal.Should().Be(250m, "a prévia não grava nada");

        var r = await troca.TrocarAsync(ag, c.Sem);
        r.Sucesso.Should().BeTrue(r.Mensagem);
        var conta = await ContaAsync(a, ag);
        conta.ValorTotal.Should().Be(180m);
        conta.Descricao.Should().StartWith("Consulta sem preventivo");
        var agendamento = await a.Banco().Set<Agendamento>().AsNoTracking().SingleAsync(x => x.Id == ag);
        (agendamento.TipoDeAtendimentoId, agendamento.DuracaoEmMinutos, agendamento.Inicio).Should().Be((c.Sem, 30, new TimeOnly(9, 0)), "mesmo horário, a duração do tipo novo");
        (await a.Banco().Set<AjusteDeValorDoTitulo>().AsNoTracking().SingleAsync(x => x.TituloId == conta.Id)).Should()
            .Match<AjusteDeValorDoTitulo>(x => x.Valor == -70m && x.Origem == ServicoDaTrocaDeAtendimento.OrigemDaTroca);
        (await TrilhaAsync(a, "agenda.atendimento-trocado")).Should().ContainSingle().Which.Resumo.Should()
            .Contain("de Consulta com preventivo para Consulta sem preventivo").And.Contain("R$ 250,00").And.Contain("R$ 180,00");
        (await TrilhaAsync(a, "agenda.atendimento-trocado")).Single().UsuarioNome.Should().Be("Joana Recepção");

        // Prova negativa: o mesmo tipo de agora, e o horário cancelado, recusam com o campo certo e não mudam nada.
        (await troca.TrocarAsync(ag, c.Sem)).Campo.Should().Be("tipo");
        (await a.Servico<IServicoDaAgenda>().CancelarAsync(ag, "Paciente fictícia desmarcou")).Sucesso.Should().BeTrue();
        (await troca.TrocarAsync(ag, c.Com)).Campo.Should().Be("situacao");
        (await TrilhaAsync(a, "agenda.atendimento-trocado")).Should().HaveCount(1);
    }

    [FatoComBanco]
    public async Task Pago_e_o_novo_e_maior_a_diferenca_fica_a_receber_e_o_balcao_cobra()
    {
        var c = await CenarioAsync();
        await using var a = c.A;
        (await a.Servico<IServicoDoBalcao>().AbrirCaixaAsync(c.Gaveta, 100m)).Sucesso.Should().BeTrue();
        var ag = await MarcarAsync(c, Hoje, 9, 0, c.Sem);
        var depois = await MarcarAsync(c, Hoje, 9, 30, c.Sem, c.Outro);
        await ChegarEPagarAsync(c, ag, 180m);

        var r = await a.Servico<IServicoDaTrocaDeAtendimento>().TrocarAsync(ag, c.Com);
        r.Sucesso.Should().BeTrue(r.Mensagem);
        // 40 minutos não cabem antes das 09:30: avisa, sem mover ninguém.
        r.Valor!.AvisoDoHorario.Should().Contain("09:40").And.Contain("Outra Paciente Exemplo").And.Contain("09:30");
        (await a.Banco().Set<Agendamento>().AsNoTracking().SingleAsync(x => x.Id == depois)).Inicio.Should().Be(new TimeOnly(9, 30));
        (r.Valor!.ValorDe, r.Valor.ValorPara, r.Valor.Pago, r.Valor.AReceber, r.Valor.ADevolver).Should().Be((180m, 250m, 180m, 70m, 0m));
        var conta = await ContaAsync(a, ag);
        (conta.ValorTotal, conta.Parcelas.Single().Saldo).Should().Be((250m, 70m));

        var cobrar = await a.Servico<IServicoDoBalcao>().ReceberAsync(new PagamentoNoBalcao(ag, null, 0m, null, [new ParteInformada(FormaNoBalcao.Dinheiro, 70m)], false, Guid.NewGuid()));
        cobrar.Sucesso.Should().BeTrue(cobrar.Mensagem);
        (await ContaAsync(a, ag)).Parcelas.Single().Saldo.Should().Be(0m, "a recepção cobrou a diferença no balcão, como hoje");
    }

    [FatoComBanco]
    public async Task Pago_e_o_novo_e_menor_mostra_quanto_devolver_e_nada_sai_sozinho()
    {
        var c = await CenarioAsync();
        await using var a = c.A;
        (await a.Servico<IServicoDoBalcao>().AbrirCaixaAsync(c.Gaveta, 100m)).Sucesso.Should().BeTrue();
        var ag = await MarcarAsync(c, Hoje, 9, 0, c.Com);
        await ChegarEPagarAsync(c, ag, 250m);
        var movimentos = await a.Banco().Set<Movimento>().AsNoTracking().CountAsync();

        // v101: depois de pago, o mais barato é desconto: quem troca é quem ajusta o valor (a gerência).
        a.Usuario.Entrar("Renata Gestora", [PermissoesDaRecepcao.AjustarValorDoAtendimento, .. DaRecepcao]);
        var previa = (await a.Servico<IServicoDaTrocaDeAtendimento>().PreverTrocaAsync(ag, c.Sem)).Valor!;
        (previa.ValorPara, previa.ADevolver, previa.AReceber).Should().Be((180m, 70m, 0m));
        var r = await a.Servico<IServicoDaTrocaDeAtendimento>().TrocarAsync(ag, c.Sem);
        r.Sucesso.Should().BeTrue(r.Mensagem);
        r.Valor!.ADevolver.Should().Be(70m);
        var conta = await ContaAsync(a, ag);
        (conta.ValorTotal, conta.Parcelas.Single().ValorBaixado).Should().Be((250m, 250m), "o que foi pago não se abate: a devolução é da recepção");
        (await a.Banco().Set<Movimento>().AsNoTracking().CountAsync()).Should().Be(movimentos, "nenhuma devolução automática");
        (await TrilhaAsync(a, "agenda.atendimento-trocado")).Single().Resumo.Should().Contain("devolver R$ 70,00 ao paciente");
    }

    [FatoComBanco]
    public async Task Ajustar_valor_pede_a_permissao_e_o_motivo_e_grava_a_trilha()
    {
        var c = await CenarioAsync();
        await using var a = c.A;
        var ag = await MarcarAsync(c, Hoje.AddDays(1), 10, 0, c.Com);
        var troca = a.Servico<IServicoDaTrocaDeAtendimento>();

        // Sem a permissão (a recepção de partida): recusado, nada muda.
        var negado = await troca.AjustarValorAsync(ag, 200m, MotivoDoAjusteDeValor.Desconto, null);
        negado.Sucesso.Should().BeFalse();
        negado.Motivo.Should().Be(MotivoDaFalha.SemPermissao);
        (await ContaAsync(a, ag)).ValorTotal.Should().Be(250m);

        // Com a permissão dada a esta pessoa: o motivo é obrigatório ("Outro" pede a explicação).
        a.Usuario.Entrar("Joana Recepção", [.. DaRecepcao, PermissoesDaRecepcao.AjustarValorDoAtendimento], Guid.NewGuid());
        (await troca.PrepararAsync(ag))!.BloqueioDoAjuste.Should().BeNull();
        (await troca.AjustarValorAsync(ag, 200m, MotivoDoAjusteDeValor.Outro, "  ")).Campo.Should().Be("detalhe");
        (await troca.AjustarValorAsync(ag, 200m, (MotivoDoAjusteDeValor)99, null)).Campo.Should().Be("motivo");
        (await troca.AjustarValorAsync(ag, -1m, MotivoDoAjusteDeValor.Desconto, null)).Campo.Should().Be("valor");
        (await ContaAsync(a, ag)).ValorTotal.Should().Be(250m);

        var r = await troca.AjustarValorAsync(ag, 200m, MotivoDoAjusteDeValor.Desconto, "Paciente da campanha fictícia");
        r.Sucesso.Should().BeTrue(r.Mensagem);
        (await ContaAsync(a, ag)).ValorTotal.Should().Be(200m);
        (await TrilhaAsync(a, "titulo.valor-ajustado")).Should().ContainSingle().Which.Should()
            .Match<RegistroDeAuditoria>(x => x.Motivo == "Desconto: Paciente da campanha fictícia" && x.Resumo.Contains("R$ 200,00"));

        // Cortesia sem nada pago: a conta fica em zero (com o motivo), para a chegada não a refazer cheia (TrocaDeAtendimentoRegrasNoBancoTests).
        (await troca.AjustarValorAsync(ag, 0m, MotivoDoAjusteDeValor.Cortesia, null)).Sucesso.Should().BeTrue();
        var cortesia = await ContaAsync(a, ag);
        (cortesia.ValorTotal, cortesia.CanceladoEm).Should().Be((0m, (DateTimeOffset?)null));
    }

    [FatoComBanco]
    public async Task Ajustar_valor_de_particular_sem_conta_cria_a_conta_com_o_valor_combinado()
    {
        // Marcado num tipo ainda sem preço em Serviços e preços: não nasce conta; o ajuste cria a conta com o valor dito.
        var c = await CenarioAsync();
        await using var a = c.A;
        a.Usuario.Entrar("Renata Gestora", [.. UsuarioFalso.TodasAsPermissoes, PermissoesDasEspecialidades.Configurar, PermissoesDaRecepcao.AjustarValorDoAtendimento, .. DaRecepcao]);
        var semPreco = (await a.Servico<IServicoDaMarcacao>().CriarTipoAsync(new DadosDoTipoDeAtendimento("Avaliação sem preço", TipoDeAgendamento.Consulta, 30, null, null, null))).Valor;
        var ag = await MarcarAsync(c, Hoje.AddDays(1), 11, 0, semPreco);
        var chave = ServicoDoBalcao.ChaveDoAtendimento(ag);
        (await a.Banco().Set<Titulo>().AsNoTracking().AnyAsync(t => t.ChaveDeOrigem == chave)).Should().BeFalse();
        var troca = a.Servico<IServicoDaTrocaDeAtendimento>();
        (await troca.PrepararAsync(ag))!.BloqueioDoAjuste.Should().BeNull();

        var previa = (await troca.PreverAjusteAsync(ag, 120m)).Valor!;
        (previa.ValorDe, previa.ValorPara, previa.AReceber).Should().Be(((decimal?)null, 120m, 120m));
        (await a.Banco().Set<Titulo>().AsNoTracking().AnyAsync(t => t.ChaveDeOrigem == chave)).Should().BeFalse("a prévia não grava");
        var r = await troca.AjustarValorAsync(ag, 120m, MotivoDoAjusteDeValor.ErroDeCadastro, "Preço ainda não cadastrado");
        r.Sucesso.Should().BeTrue(r.Mensagem);
        (await ContaAsync(a, ag)).ValorTotal.Should().Be(120m);
        (await TrilhaAsync(a, "titulo.valor-ajustado")).Single().Motivo.Should().Be("Erro de cadastro: Preço ainda não cadastrado");
    }

    [FatoComBanco]
    public async Task Repasse_e_RDO_seguem_o_tipo_novo()
    {
        // O exemplo da cliente: marcou com preventivo, pagou R$ 250, é sem preventivo.
        var c = await CenarioAsync();
        await using var a = c.A;
        a.Usuario.Entrar("Renata Gestora", [.. UsuarioFalso.TodasAsPermissoes, PermissoesDaRecepcao.AjustarValorDoAtendimento, .. DaRecepcao]);
        var repasses = a.Servico<IServicoDeRepasses>();
        var opcoes = (await repasses.OpcoesParaRegraAsync()).Procedimentos;
        string Codigo(string nome) => opcoes.First(o => o.Descricao == nome).Codigo;
        foreach (var (nome, valor) in new[] { ("Consulta com preventivo", 60m), ("Consulta sem preventivo", 40m) })
        {
            var regra = await repasses.IncluirRegraAsync(new NovaRegraDeRepasse(c.Profissional, null, Codigo(nome), TipoDeRepasse.ValorFixo, valor, BaseDoRepasse.Recebido,
                new DateOnly(2026, 1, 1), OrigemDaRegra.Particular));
            regra.Sucesso.Should().BeTrue(regra.Mensagem);
        }

        (await a.Servico<IServicoDoBalcao>().AbrirCaixaAsync(c.Gaveta, 100m)).Sucesso.Should().BeTrue();
        var ag = await MarcarAsync(c, Hoje, 9, 0, c.Com);
        await ChegarEPagarAsync(c, ag, 250m);
        (await a.Servico<IServicoDaTrocaDeAtendimento>().TrocarAsync(ag, c.Sem)).Sucesso.Should().BeTrue();
        (await a.Servico<IServicoDoAtendimento>().MarcarAtendidoAsync(ag)).Sucesso.Should().BeTrue();

        var previa = (await repasses.CalcularPreviaAsync(c.Profissional, 2026, 11))!;
        previa.Producao.Where(l => l.Origem == OrigemDaProducao.Particular && l.AgendamentoId == ag).Select(l => l.Valor).Should()
            .Equal([40m], "a regra do tipo novo (sem preventivo), não a de antes (R$ 60)");

        var rdo = await a.Servico<ICentralDeRelatorios>().GerarAsync(new PedidoDeRelatorio(TipoDeRelatorio.Rdo, Hoje, Hoje));
        var itens = rdo.Tabelas.Single(t => t.Titulo == "Produção por tipo de atendimento").Linhas.Select(l => l[0]?.ToString() ?? string.Empty).ToList();
        itens.Should().Contain(s => s.StartsWith("Consulta sem preventivo", StringComparison.Ordinal));
        itens.Should().NotContain(s => s.StartsWith("Consulta com preventivo", StringComparison.Ordinal), "o atendimento foi trocado");
    }

    [Fact]
    public void Convenio_com_guia_criada_nao_troca_e_o_particular_atendido_troca()
    {
        var autor = new Autor(null, "Joana Recepção");
        var agora = new DateTimeOffset(2026, 11, 12, 9, 0, 0, TimeSpan.FromHours(-3));
        Agendamento Atendido(Guid? convenio)
        {
            var x = Agendamento.Marcar(Guid.NewGuid(), Guid.NewGuid(), Hoje, new TimeOnly(9, 0), 30, TipoDeAgendamento.Consulta, convenio, false, null, null, autor, agora,
                Guid.NewGuid());
            x.RegistrarChegada(Hoje, autor, agora);
            x.MarcarAtendido(autor, agora);
            return x;
        }

        var convenio = Atendido(Guid.NewGuid());
        var tipo = Guid.NewGuid();
        convenio.TrocarTipoDeAtendimento(tipo, TipoDeAgendamento.Exame, "40901114", 20); // sem guia ainda: troca
        convenio.TipoDeAtendimentoId.Should().Be(tipo);
        convenio.RegistrarGuia(Guid.NewGuid());
        var recusa = () => convenio.TrocarTipoDeAtendimento(Guid.NewGuid(), TipoDeAgendamento.Consulta, null, 30);
        recusa.Should().Throw<RegraVioladaException>().WithMessage("*guia*");
        convenio.Tipo.Should().Be(TipoDeAgendamento.Exame, "a recusa não muda nada");

        var particular = Atendido(null);
        particular.TrocarTipoDeAtendimento(tipo, TipoDeAgendamento.Consulta, null, 40);
        (particular.TipoDeAtendimentoId, particular.DuracaoEmMinutos, particular.Situacao).Should().Be((tipo, 40, SituacaoDoAgendamento.Atendido));
    }
}
