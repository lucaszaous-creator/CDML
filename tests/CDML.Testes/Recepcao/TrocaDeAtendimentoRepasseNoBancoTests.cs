using CDML.Aplicacao.Cadastros.Especialidades;
using CDML.Aplicacao.Financeiro;
using CDML.Aplicacao.Financeiro.Particular;
using CDML.Aplicacao.Recepcao;
using CDML.Dominio.Financeiro;
using CDML.Dominio.Recepcao;
using CDML.Testes.Financeiro.Apoio;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using static CDML.Testes.Recepcao.TrocaDeAtendimentoNoBancoTests;

namespace CDML.Testes.Recepcao;

/// <summary>
/// v101 (decisões do Chefe, 02/12/2026), num PostgreSQL de verdade com dados fictícios: a devolução ligada ao atendimento abate o
/// repasse percentual; o repasse já fechado não se refaz (a diferença vira ajuste no próximo); trocar por um mais barato depois de
/// atendido ou pago pede a permissão de ajustar o valor, e sem ela a recepção pede ao gerente. Mesmo cenário de
/// <see cref="TrocaDeAtendimentoNoBancoTests"/>: "com preventivo" R$ 250, "sem preventivo" R$ 180.
/// </summary>
public class TrocaDeAtendimentoRepasseNoBancoTests
{
    private static void Gestora(Cenario c) =>
        c.A.Usuario.Entrar("Renata Gestora", [.. UsuarioFalso.TodasAsPermissoes, PermissoesDaRecepcao.AjustarValorDoAtendimento, PermissoesDaRecepcao.DarDesconto, PermissoesDoParticular.ConfigurarTabelaDoParticular,
            PermissoesDasEspecialidades.Configurar, .. DaRecepcao]);

    private static async Task<Cenario> ComRegrasAsync(TipoDeRepasse tipo, decimal com, decimal sem)
    {
        var c = await CenarioAsync();
        Gestora(c);
        var repasses = c.A.Servico<IServicoDeRepasses>();
        foreach (var (nome, valor) in new[] { ("Consulta com preventivo", com), ("Consulta sem preventivo", sem) })
        {
            var codigo = (await repasses.OpcoesParaRegraAsync()).Procedimentos.First(o => o.Descricao == nome).Codigo;
            var r = await repasses.IncluirRegraAsync(new NovaRegraDeRepasse(c.Profissional, null, codigo, tipo, valor, BaseDoRepasse.Recebido, new DateOnly(2026, 1, 1),
                OrigemDaRegra.Particular));
            r.Sucesso.Should().BeTrue(r.Mensagem);
        }

        (await c.A.Servico<IServicoDoBalcao>().AbrirCaixaAsync(c.Gaveta, 100m)).Sucesso.Should().BeTrue();
        return c;
    }

    /// <summary>Pagou R$ 250 com preventivo, trocou para sem preventivo (R$ 180) e lançou a saída da devolução (R$ 70) pela troca.</summary>
    private static async Task<(Guid Ag, Guid Saida)> DevolveuAsync(Cenario c)
    {
        var a = c.A;
        var ag = await MarcarAsync(c, Hoje, 9, 0, c.Com);
        await ChegarEPagarAsync(c, ag, 250m);
        (await a.Servico<IServicoDoAtendimento>().MarcarAtendidoAsync(ag)).Sucesso.Should().BeTrue();
        (await a.Servico<IServicoDaTrocaDeAtendimento>().TrocarAsync(ag, c.Sem)).Valor!.ADevolver.Should().Be(70m);
        var balcao = a.Servico<IServicoDasEntradasESaidas>();
        var categoria = (await balcao.CategoriasDeSaidaAsync())[0].Id;
        var saida = await balcao.LancarSaidaAsync(new SaidaInformada(70m, FormaNoBalcao.Dinheiro, "Devolução a Paciente Exemplo da Troca: troca", categoria, Guid.NewGuid(),
            AgendamentoId: ag));
        saida.Sucesso.Should().BeTrue(saida.Mensagem);
        return (ag, saida.Valor);
    }

    private static Task<PreviaDoRepasse?> PreviaAsync(Cenario c, int mes = 11) => c.A.Servico<IServicoDeRepasses>().CalcularPreviaAsync(c.Profissional, 2026, mes);

    [FatoComBanco]
    public async Task Devolucao_ligada_ao_atendimento_abate_o_percentual_e_o_estorno_da_saida_devolve()
    {
        var c = await ComRegrasAsync(TipoDeRepasse.Percentual, 30m, 30m);
        await using var a = c.A;
        var (ag, saida) = await DevolveuAsync(c);

        var previa = (await PreviaAsync(c))!;
        previa.Producao.Where(l => l.Origem == OrigemDaProducao.Particular && l.AgendamentoId == ag).Sum(l => l.Valor).Should().Be(75m, "30% do recibo de R$ 250");
        previa.Ajustes.Should().ContainSingle().Which.Should().Match<AjusteNaTela>(x => x.Valor == -21m && x.Motivo.StartsWith("Devolução de R$ 70,00", StringComparison.Ordinal));
        (previa.TotalDoParticular + previa.TotalDeAjustes).Should().Be(54m, "30% de R$ 180: o recebido (250) menos o devolvido (70)");
        (await TrilhaAsync(a, RepasseDaTroca.AcaoDoAjusteDaDevolucao)).Should().ContainSingle().Which.EntidadeId.Should().Be(saida);

        // Desfeita a saída (não houve devolução), o abate sai junto: o repasse volta aos 30% do recebido.
        (await a.Servico<IServicoDasEntradasESaidas>().EstornarSaidaAsync(saida, "Lançada por engano (fictício)")).Sucesso.Should().BeTrue();
        var depois = (await PreviaAsync(c))!;
        depois.Ajustes.Should().BeEmpty();
        (depois.TotalDoParticular + depois.TotalDeAjustes).Should().Be(75m);
    }

    [FatoComBanco]
    public async Task O_abate_da_devolucao_para_no_que_entrou_no_atendimento()
    {
        var c = await ComRegrasAsync(TipoDeRepasse.Percentual, 30m, 30m);
        await using var a = c.A;
        var ag = await MarcarAsync(c, Hoje, 9, 0, c.Com);
        await ChegarEPagarAsync(c, ag, 250m);
        (await a.Servico<IServicoDoAtendimento>().MarcarAtendidoAsync(ag)).Sucesso.Should().BeTrue();
        var balcao = a.Servico<IServicoDasEntradasESaidas>();
        var categoria = (await balcao.CategoriasDeSaidaAsync())[0].Id;
        async Task<Guid> DevolverAsync(decimal valor)
        {
            var r = await balcao.LancarSaidaAsync(new SaidaInformada(valor, FormaNoBalcao.Dinheiro, "Devolução fictícia", categoria, Guid.NewGuid(), ConfirmouNegativo: true,
                AgendamentoId: ag));
            r.Sucesso.Should().BeTrue(r.Mensagem);
            return r.Valor;
        }

        async Task<decimal[]> AjustesAsync() =>
            [.. await a.Banco().Set<AjusteDeRepasse>().AsNoTracking().Where(x => x.CanceladoEm == null).OrderBy(x => x.CriadoEm).Select(x => x.Valor).ToListAsync()];

        // Digitado a mais: a saída entra inteira, mas o abate para nos 30% do que entrou (R$ 250), não de R$ 1.000.
        var demais = await DevolverAsync(1000m);
        (await AjustesAsync()).Should().Equal([-75m]);
        (await a.Banco().Set<AjusteDeRepasse>().AsNoTracking().SingleAsync()).Motivo.Should().Contain("só sobre R$ 250,00");

        // Repetida depois do teto: nada mais a abater.
        await DevolverAsync(50m);
        (await AjustesAsync()).Should().Equal([-75m], "o profissional não perde mais do que recebeu pelo atendimento");

        // Desfeita a de R$ 1.000, o teto volta: a próxima devolução abate de novo.
        (await balcao.EstornarSaidaAsync(demais, "Digitada a mais (fictício)")).Sucesso.Should().BeTrue();
        (await AjustesAsync()).Should().BeEmpty();
        await DevolverAsync(50m);
        (await AjustesAsync()).Should().Equal([-15m]);

        // Com desconto, o teto é o líquido: R$ 250 com R$ 50 de desconto entram R$ 200; a devolução de R$ 1.000 abate 30% de 200.
        var comDesconto = await MarcarAsync(c, Hoje, 10, 0, c.Com, c.Outro);
        (await a.Servico<IServicoDoAtendimento>().RegistrarChegadaAsync(comDesconto, new ConferenciaDaChegada("(11) 90000-0072", null, null))).Sucesso.Should().BeTrue();
        var pago = await a.Servico<IServicoDoBalcao>().ReceberAsync(new PagamentoNoBalcao(comDesconto, null, 50m, "Desconto fictício", [new ParteInformada(FormaNoBalcao.Dinheiro, 200m)],
            false, Guid.NewGuid()));
        pago.Sucesso.Should().BeTrue(pago.Mensagem);
        (await a.Servico<IServicoDoAtendimento>().MarcarAtendidoAsync(comDesconto)).Sucesso.Should().BeTrue();
        var r = await balcao.LancarSaidaAsync(new SaidaInformada(1000m, FormaNoBalcao.Dinheiro, "Devolução fictícia", categoria, Guid.NewGuid(), ConfirmouNegativo: true,
            AgendamentoId: comDesconto));
        r.Sucesso.Should().BeTrue(r.Mensagem);
        (await AjustesAsync()).Should().Equal([-15m, -60m], "30% do líquido (R$ 200), não do cobrado antes do desconto (R$ 250)");
    }

    [FatoComBanco]
    public async Task Devolucao_de_atendimento_que_nao_gerou_repasse_nao_abate()
    {
        var c = await ComRegrasAsync(TipoDeRepasse.Percentual, 30m, 30m);
        await using var a = c.A;
        var balcao = a.Servico<IServicoDasEntradasESaidas>();
        var categoria = (await balcao.CategoriasDeSaidaAsync())[0].Id;
        Task<Resultado<Guid>> DevolverAsync(Guid ag) => balcao.LancarSaidaAsync(new SaidaInformada(70m, FormaNoBalcao.Dinheiro, "Devolução fictícia", categoria, Guid.NewGuid(),
            ConfirmouNegativo: true, AgendamentoId: ag));

        // Pago antes, trocado e ainda não atendido: a devolução entra no caixa, o repasse não muda.
        var marcado = await MarcarAsync(c, Hoje, 9, 0, c.Com);
        await ChegarEPagarAsync(c, marcado, 250m);
        (await a.Servico<IServicoDaTrocaDeAtendimento>().TrocarAsync(marcado, c.Sem)).Valor!.ADevolver.Should().Be(70m);
        (await DevolverAsync(marcado)).Sucesso.Should().BeTrue();

        // Pago antes e cancelado: idem.
        var cancelado = await MarcarAsync(c, Hoje.AddDays(4), 9, 0, c.Com, c.Outro);
        var pagoAntes = await a.Servico<IServicoDoBalcao>().ReceberAsync(new PagamentoNoBalcao(cancelado, null, 0m, null, [new ParteInformada(FormaNoBalcao.Dinheiro, 250m)], false,
            Guid.NewGuid()));
        pagoAntes.Sucesso.Should().BeTrue(pagoAntes.Mensagem);
        (await a.Servico<IServicoDaAgenda>().CancelarAsync(cancelado, "Paciente desistiu (fictício)")).Sucesso.Should().BeTrue();
        (await DevolverAsync(cancelado)).Sucesso.Should().BeTrue();

        (await a.Banco().Set<AjusteDeRepasse>().AsNoTracking().CountAsync()).Should().Be(0, "nenhum repasse nasceu desses atendimentos: nada a abater");
        (await TrilhaAsync(a, RepasseDaTroca.AcaoDaBaseDaDevolucao)).Should().BeEmpty();
    }

    [FatoComBanco]
    public async Task Devolvido_antes_do_atendimento_o_atendido_ja_desconta()
    {
        // Chefe (02/12): uma regra só, em qualquer ordem: pago, trocado, devolvido e só depois atendido.
        var c = await ComRegrasAsync(TipoDeRepasse.Percentual, 30m, 30m);
        await using var a = c.A;
        var ag = await MarcarAsync(c, Hoje, 9, 0, c.Com);
        await ChegarEPagarAsync(c, ag, 250m);
        (await a.Servico<IServicoDaTrocaDeAtendimento>().TrocarAsync(ag, c.Sem)).Valor!.ADevolver.Should().Be(70m);
        var balcao = a.Servico<IServicoDasEntradasESaidas>();
        var categoria = (await balcao.CategoriasDeSaidaAsync())[0].Id;
        var saida = await balcao.LancarSaidaAsync(new SaidaInformada(70m, FormaNoBalcao.Dinheiro, "Devolução fictícia", categoria, Guid.NewGuid(), AgendamentoId: ag));
        saida.Sucesso.Should().BeTrue(saida.Mensagem);
        (await a.Banco().Set<AjusteDeRepasse>().AsNoTracking().CountAsync()).Should().Be(0, "ainda não atendido: nada a abater");

        (await a.Servico<IServicoDoAtendimento>().MarcarAtendidoAsync(ag)).Sucesso.Should().BeTrue();
        var previa = (await PreviaAsync(c))!;
        previa.Ajustes.Should().ContainSingle(x => x.Valor == -21m);
        (previa.TotalDoParticular + previa.TotalDeAjustes).Should().Be(54m, "30% do recebido (250) menos o devolvido (70), como na ordem inversa");

        // A mesma trilha da devolução depois do atendimento: desfazer a saída devolve o abate.
        (await balcao.EstornarSaidaAsync(saida.Valor, "Lançada por engano (fictício)")).Sucesso.Should().BeTrue();
        (await PreviaAsync(c))!.Ajustes.Should().BeEmpty();
    }

    [FatoComBanco]
    public async Task Devolucao_com_valor_fixo_nao_mexe_no_repasse_e_saida_sem_atendimento_tambem_nao()
    {
        var c = await ComRegrasAsync(TipoDeRepasse.ValorFixo, 60m, 40m);
        await using var a = c.A;
        await DevolveuAsync(c);
        (await PreviaAsync(c))!.Ajustes.Should().BeEmpty("o valor fixo não depende do que entrou");

        // Uma saída comum (sem atendimento) nunca gera ajuste; um atendimento que não existe é recusado sem lançar nada.
        var balcao = a.Servico<IServicoDasEntradasESaidas>();
        var categoria = (await balcao.CategoriasDeSaidaAsync())[0].Id;
        (await balcao.LancarSaidaAsync(new SaidaInformada(10m, FormaNoBalcao.Dinheiro, "Material de escritório fictício", categoria, Guid.NewGuid()))).Sucesso.Should().BeTrue();
        var recusa = await balcao.LancarSaidaAsync(new SaidaInformada(10m, FormaNoBalcao.Dinheiro, "Devolução fictícia", categoria, Guid.NewGuid(), AgendamentoId: Guid.NewGuid()));
        (recusa.Sucesso, recusa.Campo).Should().Be((false, (string?)"motivo"));
        (await a.Banco().Set<AjusteDeRepasse>().AsNoTracking().CountAsync()).Should().Be(0);
    }

    [FatoComBanco]
    public async Task Troca_com_o_repasse_fechado_nao_refaz_o_recibo_e_a_diferenca_vira_ajuste_no_proximo()
    {
        var c = await ComRegrasAsync(TipoDeRepasse.ValorFixo, 60m, 40m);
        await using var a = c.A;
        var ag = await MarcarAsync(c, Hoje, 9, 0, c.Com);
        await ChegarEPagarAsync(c, ag, 250m);
        (await a.Servico<IServicoDoAtendimento>().MarcarAtendidoAsync(ag)).Sucesso.Should().BeTrue();
        a.Relogio.Hoje = new DateOnly(2026, 12, 2);
        var repasses = a.Servico<IServicoDeRepasses>();
        var fechou = await repasses.FecharAsync(new PedidoDeFechamentoDeRepasse(c.Profissional, 2026, 11, new DateOnly(2026, 12, 10)));
        fechou.Sucesso.Should().BeTrue(fechou.Mensagem);
        var troca = a.Servico<IServicoDaTrocaDeAtendimento>();

        var previa = (await troca.PreverTrocaAsync(ag, c.Sem)).Valor!;
        previa.AvisoDoRepasse.Should().Be("O repasse de Dra. Exemplo da Troca deste atendimento já foi fechado: a diferença (−R$ 20,00) entra como ajuste no repasse de 12/2026.");
        (await a.Banco().Set<AjusteDeRepasse>().AsNoTracking().CountAsync()).Should().Be(0, "a prévia não grava");

        (await troca.TrocarAsync(ag, c.Sem)).Sucesso.Should().BeTrue();
        var ajuste = await a.Banco().Set<AjusteDeRepasse>().AsNoTracking().SingleAsync();
        (ajuste.Ano, ajuste.Mes, ajuste.Valor).Should().Be((2026, 12, -20m), "40 do tipo novo menos os 60 já pagos, no próximo repasse");
        ajuste.Motivo.Should().StartWith("Ajuste da troca de 02/12/2026: Paciente Exemplo da Troca, atendimento de 12/11/2026");
        (await TrilhaAsync(a, "repasse.ajuste.troca")).Should().ContainSingle();

        // Fechado é fechado: o mês fechado segue com os R$ 60; a próxima prévia traz o ajuste.
        (await PreviaAsync(c))!.Fechamento.Should().NotBeNull();
        (await a.Banco().Set<ItemDaProducaoNoFechamento>().AsNoTracking().Where(i => i.AgendamentoId == ag).SumAsync(i => i.Valor)).Should().Be(60m);
        (await PreviaAsync(c, 12))!.Ajustes.Should().ContainSingle(x => x.Valor == -20m);
    }

    [FatoComBanco]
    public async Task Troca_sem_repasse_fechado_nao_gera_ajuste()
    {
        var c = await ComRegrasAsync(TipoDeRepasse.ValorFixo, 60m, 40m);
        await using var a = c.A;
        var ag = await MarcarAsync(c, Hoje, 9, 0, c.Com);
        await ChegarEPagarAsync(c, ag, 250m);
        (await a.Servico<IServicoDoAtendimento>().MarcarAtendidoAsync(ag)).Sucesso.Should().BeTrue();
        var r = await a.Servico<IServicoDaTrocaDeAtendimento>().TrocarAsync(ag, c.Sem);
        r.Valor!.AvisoDoRepasse.Should().BeNull("o repasse aberto já segue o tipo novo");
        (await a.Banco().Set<AjusteDeRepasse>().AsNoTracking().CountAsync()).Should().Be(0);
    }

    [FatoComBanco]
    public async Task Mais_barato_depois_de_pago_ou_atendido_pede_o_gerente_e_antes_e_livre()
    {
        var c = await CenarioAsync();
        await using var a = c.A;
        (await a.Servico<IServicoDoBalcao>().AbrirCaixaAsync(c.Gaveta, 100m)).Sucesso.Should().BeTrue();
        var troca = a.Servico<IServicoDaTrocaDeAtendimento>();

        // Pago: a recepção vê por quê, não troca, e pede ao gerente (um recado só, mesmo pedindo duas vezes).
        var pago = await MarcarAsync(c, Hoje, 9, 0, c.Com);
        await ChegarEPagarAsync(c, pago, 250m);
        (await troca.PreverTrocaAsync(pago, c.Sem)).Valor!.PedeOGerente.Should().Contain("depois de pago").And.Contain("Peça ao gerente");
        var recusa = await troca.TrocarAsync(pago, c.Sem);
        (recusa.Sucesso, recusa.Campo).Should().Be((false, (string?)"tipo"));
        (await ContaAsync(a, pago)).ValorTotal.Should().Be(250m, "nada muda sem a permissão");
        var pedido = await troca.PedirAoGerenteAsync(pago, c.Sem);
        pedido.Sucesso.Should().BeTrue(pedido.Mensagem);
        (await troca.PedirAoGerenteAsync(pago, c.Sem)).Valor.Should().Be(pedido.Valor, "o mesmo pedido aberto não se repete");
        var recado = await a.Banco().Set<Recado>().AsNoTracking().SingleAsync();
        (recado.Destino, recado.Assunto, recado.PacienteId).Should().Be((DestinoDoRecado.Gerencia, ServicoDaTrocaDeAtendimento.AssuntoDoPedido, c.Paciente));
        recado.Texto.Should().Contain("Consulta com preventivo").And.Contain("Consulta sem preventivo").And.Contain("R$ 180,00");

        // Para o mais caro, ou antes do atendimento e sem pagamento, é livre; e o pedido ao gerente não cabe.
        (await troca.PreverTrocaAsync(pago, c.Com)).Valor?.PedeOGerente.Should().BeNull();
        var livre = await MarcarAsync(c, Hoje.AddDays(4), 9, 0, c.Com, c.Outro);
        (await troca.PreverTrocaAsync(livre, c.Sem)).Valor!.PedeOGerente.Should().BeNull();
        (await troca.PedirAoGerenteAsync(livre, c.Sem)).Campo.Should().Be("tipo");
        (await troca.TrocarAsync(livre, c.Sem)).Sucesso.Should().BeTrue();

        // Atendido sem pagamento também pede (a recepção marca atendido pelo serviço do atendimento).
        var atendido = await MarcarAsync(c, Hoje, 10, 0, c.Com, c.Outro);
        (await a.Servico<IServicoDoAtendimento>().RegistrarChegadaAsync(atendido, new ConferenciaDaChegada("(11) 90000-0072", null, null))).Sucesso.Should().BeTrue();
        Gestora(c);
        (await a.Servico<IServicoDoAtendimento>().MarcarAtendidoAsync(atendido)).Sucesso.Should().BeTrue();
        a.Usuario.Entrar("Joana Recepção", DaRecepcao, Guid.NewGuid());
        (await troca.PreverTrocaAsync(atendido, c.Sem)).Valor!.PedeOGerente.Should().Contain("depois de atendido");

        // Com a permissão (a gerência), a mesma troca passa.
        Gestora(c);
        (await troca.PreverTrocaAsync(pago, c.Sem)).Valor!.PedeOGerente.Should().BeNull();
        (await troca.TrocarAsync(pago, c.Sem)).Valor!.ADevolver.Should().Be(70m);
    }
}
