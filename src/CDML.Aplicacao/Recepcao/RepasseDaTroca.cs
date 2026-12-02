using CDML.Aplicacao.Financeiro.Dados;
using CDML.Dominio.Financeiro;
using CDML.Dominio.Recepcao;

namespace CDML.Aplicacao.Recepcao;

/// <summary>
/// v101 (Chefe, 02/12/2026): o repasse depois da troca do atendimento e da devolução, num lugar só.
/// <list type="bullet">
/// <item>Repasse fechado é fechado: a troca não refaz o recibo já repassado; a diferença (tipo novo menos o que foi pago ao
///   profissional) entra como ajuste no próximo repasse dele, com a linha "Ajuste da troca de dd/MM/aaaa".</item>
/// <item>A devolução ao paciente ligada ao atendimento abate o repasse percentual (o percentual é sobre o recebido menos o
///   devolvido), como ajuste no repasse ainda aberto. O valor fixo não muda com a devolução.</item>
/// </list>
/// O ajuste é o de sempre (<see cref="AjusteDeRepasse"/>): aparece na prévia do repasse, com o motivo, e a gestão pode cancelá-lo.
/// </summary>
public static class RepasseDaTroca
{
    /// <summary>A trilha que liga a saída da devolução ao ajuste que ela gerou (para o estorno da saída desfazer o ajuste).</summary>
    public const string AcaoDoAjusteDaDevolucao = "repasse.ajuste.devolucao";

    /// <summary>
    /// A trilha que liga a devolução ao atendimento, com a base que abateu ("{saidaId:N}|{base}"): o teto das próximas devoluções.
    /// </summary>
    public const string AcaoDaBaseDaDevolucao = "repasse.devolucao.base";

    /// <summary>
    /// Quanto ainda pode abater o repasse por devolução deste atendimento: o recebido vivo no balcão menos o que as devoluções
    /// vivas já abateram. Uma devolução maior (digitada a mais, ou repetida) entra no caixa, mas o abate para no teto.
    /// </summary>
    public static async Task<decimal> TetoDaDevolucaoAsync(IDadosDoFinanceiro dados, Guid agendamentoId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dados);
        var recebido = (await dados.ListarAsync(dados.Ler<RecebimentoNoBalcao>().Where(x => x.AgendamentoId == agendamentoId && x.EstornadoEm == null)
            .Select(x => x.Valor - x.Desconto), ct).ConfigureAwait(false)).Sum(); // o líquido: Valor é o cobrado antes do desconto
        var marcas = (await dados.ListarAsync(dados.Ler<RegistroDeAuditoria>().Where(x => x.Acao == AcaoDaBaseDaDevolucao && x.EntidadeId == agendamentoId)
            .Select(x => x.Motivo), ct).ConfigureAwait(false)).Select(LerMarca).Where(m => m is not null).Select(m => m!.Value).ToList();
        var ids = marcas.Select(m => m.SaidaId).ToList();
        var vivas = (await dados.ListarAsync(dados.Ler<Movimento>().Where(x => ids.Contains(x.Id) && x.EstornadoPorId == null).Select(x => x.Id), ct).ConfigureAwait(false))
            .ToHashSet();
        return Math.Max(0m, recebido - marcas.Where(m => vivas.Contains(m.SaidaId)).Sum(m => m.Base));
    }

    /// <summary>A trilha que liga toda devolução ao atendimento ("{saidaId:N}|{devolvido}"), abatida ou ainda não (antes do atendimento).</summary>
    public const string AcaoDaDevolucaoLigada = "repasse.devolucao.ligada";

    /// <summary>
    /// Chefe (02/12/2026), uma regra só: o repasse percentual do atendimento é sobre o recebido menos o devolvido, em qualquer ordem.
    /// A devolução fica ligada ao atendimento; se ele já gerou repasse (atendido), abate agora; senão, abate quando for atendido
    /// (<see cref="AbaterAsDevolucoesAnterioresAsync"/>). Falta ou cancelamento: nunca abate. Sem salvar (no ato de quem chama).
    /// </summary>
    public static async Task DevolverAsync(IDadosDoFinanceiro dados, Agendamento a, Guid saidaId, decimal devolvido, DateOnly hoje, Autor autor, DateTimeOffset agora,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dados);
        ArgumentNullException.ThrowIfNull(a);
        dados.Adicionar(RegistroDeAuditoria.Novo(AcaoDaDevolucaoLigada, nameof(Agendamento), a.Id,
            $"Devolução de {Dinheiro.Formatar(devolvido)} ligada ao atendimento de {a.Data:dd/MM/yyyy}", Marca(saidaId, devolvido), autor, agora));
        if (!GerouRepasse(a)) return;
        var teto = await TetoDaDevolucaoAsync(dados, a.Id, ct).ConfigureAwait(false);
        await AbaterAsync(dados, a, saidaId, devolvido, teto, hoje, autor, agora, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Ao marcar atendido: as devoluções vivas ligadas antes do atendimento abatem agora (as já abatidas não repetem; o teto vale).
    /// Sem salvar (no mesmo salvamento do atendido).
    /// </summary>
    public static async Task AbaterAsDevolucoesAnterioresAsync(IDadosDoFinanceiro dados, Agendamento a, DateOnly hoje, Autor autor, DateTimeOffset agora,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dados);
        ArgumentNullException.ThrowIfNull(a);
        if (a.ConvenioId is not null || !GerouRepasse(a)) return;
        var id = a.Id;
        var ligadas = (await dados.ListarAsync(dados.Ler<RegistroDeAuditoria>().Where(x => x.Acao == AcaoDaDevolucaoLigada && x.EntidadeId == id).Select(x => x.Motivo), ct)
            .ConfigureAwait(false)).Select(LerMarca).Where(m => m is not null).Select(m => m!.Value).ToList();
        if (ligadas.Count == 0) return;
        var ids = ligadas.Select(m => m.SaidaId).ToList();
        var vivas = (await dados.ListarAsync(dados.Ler<Movimento>().Where(x => ids.Contains(x.Id) && x.EstornadoPorId == null).Select(x => x.Id), ct).ConfigureAwait(false))
            .ToHashSet();
        var abatidas = (await dados.ListarAsync(dados.Ler<RegistroDeAuditoria>().Where(x => x.Acao == AcaoDoAjusteDaDevolucao && x.EntidadeId != null && ids.Contains(x.EntidadeId.Value))
            .Select(x => x.EntidadeId!.Value), ct).ConfigureAwait(false)).ToHashSet();
        var teto = await TetoDaDevolucaoAsync(dados, id, ct).ConfigureAwait(false);
        foreach (var m in ligadas.Where(m => vivas.Contains(m.SaidaId) && !abatidas.Contains(m.SaidaId)))
        {
            teto -= await AbaterAsync(dados, a, m.SaidaId, m.Base, teto, hoje, autor, agora, ct).ConfigureAwait(false);
        }
    }

    /// <summary>O abate de uma devolução, até o teto: o ajuste e as duas trilhas (ajuste e base). Devolve a base usada.</summary>
    private static async Task<decimal> AbaterAsync(IDadosDoFinanceiro dados, Agendamento a, Guid saidaId, decimal devolvido, decimal teto, DateOnly hoje, Autor autor,
        DateTimeOffset agora, CancellationToken ct)
    {
        var baseDoAbate = Math.Min(devolvido, teto);
        if (baseDoAbate <= 0) return 0m;
        var abate = await AbateDaDevolucaoAsync(dados, a, baseDoAbate, ct).ConfigureAwait(false);
        if (abate <= 0) return 0m;
        var sobre = baseDoAbate < devolvido ? $" (só sobre {Dinheiro.Formatar(baseDoAbate)}: o que entrou no atendimento)" : string.Empty;
        var ajuste = await AjustarAsync(dados, a.ProfissionalId, -abate,
            $"Devolução de {Dinheiro.Formatar(devolvido)} ao paciente (atendimento de {a.Data:dd/MM/yyyy}): o percentual sai do devolvido{sobre}", hoje, autor, agora, ct)
            .ConfigureAwait(false);
        dados.Adicionar(RegistroDeAuditoria.Novo(AcaoDoAjusteDaDevolucao, nameof(Movimento), saidaId,
            $"Repasse do atendimento de {a.Data:dd/MM/yyyy}: {Dinheiro.Formatar(-abate)} pela devolução", ajuste.ChaveDeOrigem, autor, agora));
        dados.Adicionar(RegistroDeAuditoria.Novo(AcaoDaBaseDaDevolucao, nameof(Agendamento), a.Id,
            $"Devolução de {Dinheiro.Formatar(devolvido)}: abate o repasse sobre {Dinheiro.Formatar(baseDoAbate)}", Marca(saidaId, baseDoAbate), autor, agora));
        return baseDoAbate;
    }

    /// <summary>O texto da trilha da base: a saída e quanto dela abateu.</summary>
    public static string Marca(Guid saidaId, decimal @base) => $"{saidaId:N}|{@base.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    private static (Guid SaidaId, decimal Base)? LerMarca(string? marca) =>
        marca?.Split('|') is [var id, var b] && Guid.TryParseExact(id, "N", out var saida)
            && decimal.TryParse(b, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var valor)
            ? (saida, valor) : null;

    /// <summary>O primeiro mês, a partir de hoje, em que o repasse do profissional ainda não foi fechado.</summary>
    public static async Task<(int Ano, int Mes)> CompetenciaAbertaAsync(IDadosDoFinanceiro dados, Guid profissionalId, DateOnly hoje, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dados);
        var fechados = (await dados.ListarAsync(dados.Ler<FechamentoDeRepasse>().Where(f => f.ProfissionalId == profissionalId && f.EstornadoEm == null)
            .Select(f => new { f.Ano, f.Mes }), ct).ConfigureAwait(false)).Select(f => (f.Ano, f.Mes)).ToHashSet();
        var mes = new DateOnly(hoje.Year, hoje.Month, 1);
        while (fechados.Contains((mes.Year, mes.Month))) mes = mes.AddMonths(1);
        return (mes.Year, mes.Month);
    }

    /// <summary>A regra de repasse do particular para o atendimento com o tipo dado (nula: sem regra).</summary>
    public static async Task<RegraDeRepasse?> RegraAsync(IDadosDoFinanceiro dados, Agendamento a, TipoDeAgendamento natureza, string? codigo, Guid? tipoId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dados);
        ArgumentNullException.ThrowIfNull(a);
        var prof = a.ProfissionalId;
        var regras = await dados.ListarAsync(dados.Ler<RegraDeRepasse>().Where(r => r.ProfissionalId == prof), ct).ConfigureAwait(false);
        return MotorDoRepasseParticular.EscolherRegra(regras, prof, natureza, codigo, a.Data, tipoId);
    }

    /// <summary>
    /// A diferença que a troca para o tipo dado deixa no que já foi repassado do atendimento (só a consulta: os procedimentos não
    /// mudam com o tipo). Nula: nada repassado ainda (o repasse aberto já segue o tipo novo) ou sem regra para o tipo novo.
    /// </summary>
    public static async Task<decimal?> DiferencaNoFechadoAsync(IDadosDoFinanceiro dados, Agendamento a, TipoDeAgendamento natureza, string? codigo, Guid? tipoId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dados);
        ArgumentNullException.ThrowIfNull(a);
        var id = a.Id;
        var fechados = await dados.ListarAsync(
            from item in dados.Ler<ItemDaProducaoNoFechamento>()
            join f in dados.Ler<FechamentoDeRepasse>() on item.FechamentoId equals f.Id
            where item.AgendamentoId == id && item.Origem == OrigemDaProducao.Particular && item.EstornadoEm == null && f.EstornadoEm == null
            select new { item.ChaveDeOrigem, item.Quantidade, item.ValorBase, item.Valor }, ct).ConfigureAwait(false);
        var consulta = fechados.Where(i => i.ChaveDeOrigem.EndsWith(":consulta", StringComparison.Ordinal)).ToList();
        if (consulta.Count == 0) return null;
        if (await RegraAsync(dados, a, natureza, codigo, tipoId, ct).ConfigureAwait(false) is not { } regra) return null;
        var novo = regra.Tipo == TipoDeRepasse.Percentual
            ? consulta.Sum(i => Dinheiro.Arredondar(i.ValorBase * regra.Valor / 100m))
            : Dinheiro.Arredondar(regra.Valor * consulta[0].Quantidade); // o fixo conta uma vez por atendimento
        var diferenca = novo - consulta.Sum(i => i.Valor);
        return diferenca == 0 ? null : diferenca;
    }

    /// <summary>
    /// v101 (Chefe, 02/12/2026): só o atendimento que gerou repasse (atendido) tem o que abater. Falta, cancelamento ou ainda não
    /// atendido: a devolução não toca no repasse.
    /// </summary>
    public static bool GerouRepasse(Agendamento a)
    {
        ArgumentNullException.ThrowIfNull(a);
        return a.Situacao == SituacaoDoAgendamento.Atendido || a.AtendidoEm is not null;
    }

    /// <summary>Quanto a devolução tira do repasse do atendimento: o percentual da regra sobre o devolvido; com valor fixo, nada.</summary>
    public static async Task<decimal> AbateDaDevolucaoAsync(IDadosDoFinanceiro dados, Agendamento a, decimal devolvido, CancellationToken ct)
    {
        var regra = await RegraAsync(dados, a, a.Tipo, a.CodigoDoProcedimento, a.TipoDeAtendimentoId, ct).ConfigureAwait(false);
        return regra is { Tipo: TipoDeRepasse.Percentual } ? Dinheiro.Arredondar(devolvido * regra.Valor / 100m) : 0m;
    }

    /// <summary>O ajuste no primeiro repasse ainda aberto do profissional (sem salvar: no mesmo ato de quem chama).</summary>
    public static async Task<AjusteDeRepasse> AjustarAsync(IDadosDoFinanceiro dados, Guid profissionalId, decimal valor, string motivo, DateOnly hoje, Autor autor,
        DateTimeOffset agora, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dados);
        var (ano, mes) = await CompetenciaAbertaAsync(dados, profissionalId, hoje, ct).ConfigureAwait(false);
        var ajuste = AjusteDeRepasse.Criar(profissionalId, ano, mes, valor, motivo, autor, agora);
        dados.Adicionar(ajuste);
        return ajuste;
    }
}
