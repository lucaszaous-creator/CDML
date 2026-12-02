using CDML.Aplicacao.Financeiro;
using CDML.Dominio.Cadastros;
using CDML.Dominio.Financeiro;
using CDML.Dominio.Recepcao;

namespace CDML.Aplicacao.Recepcao;

/// <summary>
/// Entradas e saídas do dia (caixa simples, dono, 26/11/2026). As entradas são os recebimentos do balcão e da venda de pacote; as
/// saídas, o "Lançar saída". Os mesmos movimentos que o financeiro já lê (conta, categoria, quem lançou): nada de conferência de caixa.
/// </summary>
public sealed partial class ServicoDoBalcao : IServicoDasEntradasESaidas
{
    /// <summary>A observação da baixa da primeira parcela na venda de pacote (é ela que faz do movimento uma entrada do balcão).</summary>
    public const string ObservacaoDaVendaDePacote = LeituraDasEntradasESaidas.ObservacaoDaVendaDePacote;

    public const string NomeDaCategoriaPadraoDeSaida = "Outras despesas";

    private static readonly FormaNoBalcao[] FormasDoDia = [FormaNoBalcao.Dinheiro, FormaNoBalcao.Pix, FormaNoBalcao.CartaoDeDebito, FormaNoBalcao.CartaoDeCredito];

    public async Task<DiaDasEntradasESaidas> DiaAsync(FiltroDoDia filtro, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filtro);
        if (!Usuario.Pode(PermissoesDoFinanceiro.Ver))
        {
            ExigirLeitura(PermissoesDaRecepcao.ReceberNoBalcao);
        }

        var dia = filtro.Dia;
        var linhas = (await LeituraDasEntradasESaidas.DoPeriodoAsync(Dados, dia, dia, ct).ConfigureAwait(false)).Select(l => l.Lancamento).ToList();
        var porForma = FormasDoDia.Select(f =>
        {
            var (e, s) = LeituraDasEntradasESaidas.Totais(linhas.Where(l => l.Forma == f));
            return new TotalPorForma(f, e, s);
        }).ToList();
        var (entrou, saiu) = LeituraDasEntradasESaidas.Totais(linhas);

        var sessao = await Dados.PrimeiroAsync(Dados.Ler<SessaoDeCaixa>().Where(s => s.OperadorId == null && s.DataDeAbertura == dia).OrderByDescending(s => s.AbertaEm), ct)
            .ConfigureAwait(false);
        var fechado = sessao is { FechadaEm: not null } || (sessao is null && dia < Hoje);

        var filtradas = linhas
            .Where(l => filtro.QuemLancou is null || string.Equals(l.LancadoPor, filtro.QuemLancou, StringComparison.Ordinal))
            .Where(l => filtro.Forma is null || l.Forma == filtro.Forma)
            .OrderByDescending(l => l.Em).ThenBy(l => l.Forma).ToList();
        var quem = linhas.Select(l => l.LancadoPor).Distinct(StringComparer.Ordinal).Order(StringComparer.Create(PtBr, true)).ToList();
        var estornado = linhas.Where(l => l.Tipo == TipoDoLancamentoDoDia.Estorno).Sum(l => l.Valor);
        return new DiaDasEntradasESaidas(dia, entrou, saiu, entrou - saiu, porForma, filtradas, quem, fechado, sessao?.FechadaEm, estornado);
    }

    public async Task<IReadOnlyList<CategoriaDeSaida>> CategoriasDeSaidaAsync(CancellationToken ct = default)
    {
        if (!Usuario.Pode(PermissoesDoFinanceiro.Ver))
        {
            ExigirLeitura(PermissoesDaRecepcao.ReceberNoBalcao);
        }

        var lista = await Dados.ListarAsync(Dados.Ler<Categoria>().Where(c => c.Natureza == NaturezaDaCategoria.Despesa && c.AceitaLancamento && c.Ativa)
            .OrderBy(c => c.Codigo).Select(c => new CategoriaDeSaida(c.Id, c.Codigo, c.Nome)), ct).ConfigureAwait(false);
        // A padrão primeiro: "Outras despesas"; sem ela no plano, a primeira "outras" (código terminado em .99).
        var padrao = lista.FirstOrDefault(c => c.Nome == NomeDaCategoriaPadraoDeSaida) ?? lista.FirstOrDefault(c => c.Codigo.EndsWith(".99", StringComparison.Ordinal));
        return padrao is null ? lista : [padrao, .. lista.Where(c => c.Id != padrao.Id)];
    }

    public Task<Resultado<Guid>> LancarSaidaAsync(SaidaInformada saida, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDaRecepcao.ReceberNoBalcao, async () =>
        {
            ArgumentNullException.ThrowIfNull(saida);
            if (saida.ChaveDeIdempotencia is { } chave
                && await Dados.PrimeiroAsync(Dados.Ler<Movimento>().Where(m => m.ChaveDeIdempotencia == chave && m.Tipo == TipoDeMovimento.SaidaDoBalcao).Select(m => (Guid?)m.Id), ct)
                    .ConfigureAwait(false) is { } jaLancada)
            {
                return jaLancada; // duplo clique: a mesma saída, sem lançar duas vezes
            }

            if (!Enum.IsDefined(saida.Forma))
            {
                throw new RegraVioladaException("Escolha a forma: dinheiro, PIX, débito ou crédito.", "forma");
            }

            if (saida.CategoriaId == Guid.Empty)
            {
                throw new RegraVioladaException("Escolha a categoria da despesa (na dúvida, Outras despesas).", "categoria");
            }

            var devolucao = saida.AgendamentoId is { } agId
                ? await ObterAsync(Dados.Ler<Agendamento>().Where(x => x.Id == agId && x.ConvenioId == null), "Atendimento não encontrado: abra a devolução pela troca de novo.", "motivo", ct)
                    .ConfigureAwait(false)
                : null;
            var categoria = await ObterAsync(Dados.Ler<Categoria>().Where(c => c.Id == saida.CategoriaId), "Categoria não encontrada: escolha de novo.", "categoria", ct)
                .ConfigureAwait(false);
            if (categoria.Natureza != NaturezaDaCategoria.Despesa || !categoria.AceitaLancamento || !categoria.Ativa)
            {
                throw new RegraVioladaException("Escolha uma categoria de despesa ativa (na dúvida, Outras despesas).", "categoria");
            }

            // A regra do domínio antes de criar qualquer padrão (valor e motivo): nada nasce por uma saída recusada.
            _ = Movimento.DeSaidaDoBalcao(Guid.NewGuid(), Hoje, saida.Valor, saida.Motivo, categoria.Id, null, null, Autor, Agora, null);
            await ConferirSaldoDaFormaAsync(saida, ct).ConfigureAwait(false);

            var emDinheiro = saida.Forma == FormaNoBalcao.Dinheiro;
            await GarantirPadroesAsync(gaveta: emDinheiro, ct).ConfigureAwait(false);
            var config = await Dados.PrimeiroAsync(Dados.Ler<ConfiguracaoDoBalcao>().Where(c => c.Id == ConfiguracaoDoBalcao.IdUnico), ct).ConfigureAwait(false);
            Guid contaId;
            if (emDinheiro)
            {
                var sessaoDoDia = await SessaoDoDiaAsync(ct).ConfigureAwait(false)
                    ?? throw new RegraVioladaException("A gaveta da recepção está desativada: reative em Configuração › Cadastros › Contas financeiras.", "forma");
                contaId = sessaoDoDia.ContaFinanceiraId;
            }
            else
            {
                contaId = (saida.Forma == FormaNoBalcao.Pix ? config?.ContaDoPixId : config?.ContaDosCartoesId)
                    ?? throw new RegraVioladaException("Defina a conta do PIX e dos cartões em Configuração › Primeira configuração › Pagamento.", "forma");
            }

            var formasCadastradas = await FormasCadastradasAsync(ct).ConfigureAwait(false);
            var (conta, sessaoId) = await PrepararMovimentoAsync(contaId, Hoje, ct, "forma").ConfigureAwait(false);
            var movimento = Movimento.DeSaidaDoBalcao(conta.Id, Hoje, saida.Valor, saida.Motivo, categoria.Id,
                formasCadastradas.TryGetValue(TipoDaForma(saida.Forma), out var formaId) ? formaId : null, sessaoId, Autor, Agora, saida.ChaveDeIdempotencia);
            Dados.Adicionar(movimento);
            Auditar("balcao.saida", nameof(Movimento), movimento.Id,
                $"Saída lançada no balcão: {Moeda(saida.Valor)} em {RegrasDoBalcao.Nome(saida.Forma)} da conta {conta.Nome}, categoria {categoria.Codigo} {categoria.Nome}",
                movimento.Descricao);
            // v101 (Chefe, 02/12/2026): o percentual do profissional é sobre o recebido menos o devolvido, em qualquer ordem; com teto
            // no que entrou e só para atendimento que gerou repasse (antes do atendimento, abate quando ele for atendido).
            if (devolucao is not null) await RepasseDaTroca.DevolverAsync(Dados, devolucao, movimento.Id, saida.Valor, Hoje, Autor, Agora, ct).ConfigureAwait(false);

            await Dados.SalvarAsync(ct).ConfigureAwait(false);
            return movimento.Id;
        }, ct);

    /// <summary>
    /// v101: a saída da devolução desfeita devolve ao profissional o que o repasse tinha abatido: o ajuste ainda fora de
    /// fechamento é cancelado; o já fechado ganha o ajuste contrário no próximo repasse.
    /// </summary>
    private async Task DesfazerAbateDaDevolucaoAsync(Guid saidaId, CancellationToken ct)
    {
        var chave = await Dados.PrimeiroAsync(Dados.Ler<RegistroDeAuditoria>().Where(r => r.Acao == RepasseDaTroca.AcaoDoAjusteDaDevolucao && r.EntidadeId == saidaId)
            .Select(r => r.Motivo), ct).ConfigureAwait(false);
        if (chave is null || !chave.StartsWith("ajuste:", StringComparison.Ordinal) || !Guid.TryParseExact(chave["ajuste:".Length..], "N", out var ajusteId)) return;
        var ajuste = await Dados.PrimeiroAsync(Dados.Consultar<AjusteDeRepasse>().Where(x => x.Id == ajusteId && x.CanceladoEm == null), ct).ConfigureAwait(false);
        if (ajuste is null) return;
        if (!await Dados.ExisteAsync(Dados.Ler<ItemDaProducaoNoFechamento>().Where(i => i.ChaveDeOrigem == chave && i.EstornadoEm == null), ct).ConfigureAwait(false))
        {
            ajuste.Cancelar("A saída da devolução foi desfeita", Autor, Agora);
            Auditar("repasse.ajuste.cancelado", nameof(AjusteDeRepasse), ajuste.Id, $"Ajuste de {Moeda(ajuste.Valor)} cancelado com a saída da devolução", null);
            return;
        }

        var volta = await RepasseDaTroca.AjustarAsync(Dados, ajuste.ProfissionalId, -ajuste.Valor, $"A devolução foi desfeita: volta o abatido em {ajuste.Mes:00}/{ajuste.Ano}", Hoje, Autor,
            Agora, ct).ConfigureAwait(false);
        Auditar("repasse.ajuste.incluido", nameof(AjusteDeRepasse), volta.Id, $"Ajuste de {Moeda(volta.Valor)}: a saída da devolução foi desfeita", null);
    }

    /// <summary>Por quantos minutos quem lançou a saída pode desfazê-la sozinho (depois, só quem tem Financeiro.Estornar).</summary>
    public const int MinutosParaDesfazerSaida = 10;

    /// <summary>
    /// D5 (teste de uso de 01/12/2026): com R$ 50,00 em dinheiro no dia, uma saída de R$ 80,00 em dinheiro gravava sem perguntar. Agora
    /// a saída que deixa a forma negativa no dia (entradas − estornos − saídas, a mesma conta do rodapé) só entra confirmada. Com o
    /// recurso "Saldo em contas" desligado (v99), não pergunta.
    /// </summary>
    private async Task ConferirSaldoDaFormaAsync(SaidaInformada saida, CancellationToken ct)
    {
        if (saida.ConfirmouNegativo) return;
        // v99 (Chefe, 01/12/2026): sem o recurso "Saldo em contas" a clínica não tem caixa: não há gaveta para ficar negativa.
        if (!await CDML.Aplicacao.Recursos.RecursoNoMotor.LigadoAsync(recursos, CDML.Dominio.Recursos.CatalogoDeRecursos.SaldoEmContas, ct).ConfigureAwait(false)) return;
        var linhas = (await LeituraDasEntradasESaidas.DoPeriodoAsync(Dados, Hoje, Hoje, ct).ConfigureAwait(false)).Select(l => l.Lancamento)
            .Where(l => l.Forma == saida.Forma);
        var (entrou, saiu) = LeituraDasEntradasESaidas.Totais(linhas);
        var fica = entrou - saiu - saida.Valor;
        if (fica >= 0) return;
        var onde = saida.Forma == FormaNoBalcao.Dinheiro ? "O dinheiro da gaveta" : $"O saldo do dia em {RegrasDoBalcao.Nome(saida.Forma).ToLowerInvariant()}";
        // Reteste 2 (01/12): o sinal é o do resto do sistema (o menos tipográfico do Formato, "−R$ 170,00"), não o hífen da cultura.
        throw new RegraVioladaException($"{onde} fica negativo (−{Moeda(-fica)}): confirme a saída.", "confirmar");
    }

    public Task<Resultado<Guid>> EstornarSaidaAsync(Guid movimentoId, string? motivo, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDaRecepcao.ReceberNoBalcao, async () =>
        {
            var saida = await ObterAsync(Dados.Consultar<Movimento>().Where(m => m.Id == movimentoId && m.Tipo == TipoDeMovimento.SaidaDoBalcao),
                "Saída não encontrada: recarregue a tela.", null, ct).ConfigureAwait(false);
            var dentroDoPrazo = saida.RegistradoPorId is { } quem && quem == Usuario.Id && Agora - saida.RegistradoEm <= TimeSpan.FromMinutes(MinutosParaDesfazerSaida);
            if (!Usuario.Pode(PermissoesDoFinanceiro.Estornar) && !dentroDoPrazo)
            {
                throw new RegraVioladaException(
                    $"Só quem lançou desfaz a saída, nos primeiros {MinutosParaDesfazerSaida} minutos. Depois, quem tem a permissão de devolver estorna.", "saida");
            }

            var (_, sessao) = await PrepararMovimentoAsync(saida.ContaFinanceiraId, Hoje, ct, "motivo").ConfigureAwait(false);
            var estorno = saida.Estornar(motivo ?? string.Empty, Hoje, sessao, Autor, Agora);
            Dados.Adicionar(estorno);
            Auditar("balcao.saida.estornada", nameof(Movimento), saida.Id, $"Saída estornada: {Moeda(Math.Abs(saida.Valor))}, {saida.Descricao}", estorno.MotivoDoEstorno);
            await DesfazerAbateDaDevolucaoAsync(saida.Id, ct).ConfigureAwait(false);
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
            return estorno.Id;
        }, ct);
}
