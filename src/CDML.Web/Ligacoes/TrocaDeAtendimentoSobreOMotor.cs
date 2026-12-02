using CDML.Aplicacao.Financeiro;
using CDML.Aplicacao.Recepcao;
using CDML.Web.Contratos;
using CDML.Web.Design;

namespace CDML.Web.Ligacoes;

/// <summary>A resposta da troca (ou do ajuste) para a tela: o resultado (com o campo do erro) e o que acontece com o dinheiro.</summary>
public sealed record TrocaNaResposta(ResultadoDaAcao Resultado, PreviaDaTroca? Previa);

/// <summary>v100: "Trocar atendimento" e "Ajustar valor" no detalhe do agendamento (Recepção do dia e Agenda).</summary>
public interface ITrocaDeAtendimentoNaTela
{
    Task<TrocaNaTela?> PrepararAsync(Guid agendamentoId, CancellationToken ct = default);

    Task<TrocaNaResposta> PreverTrocaAsync(Guid agendamentoId, Guid? tipoId, CancellationToken ct = default);

    Task<TrocaNaResposta> TrocarAsync(Guid agendamentoId, Guid? tipoId, CancellationToken ct = default);

    Task<TrocaNaResposta> PreverAjusteAsync(Guid agendamentoId, decimal? valor, CancellationToken ct = default);

    /// <summary>Campos da tela: "Valor", "Motivo", "Detalhe".</summary>
    Task<TrocaNaResposta> AjustarValorAsync(Guid agendamentoId, decimal? valor, MotivoDoAjusteDeValor? motivo, string? detalhe, CancellationToken ct = default);

    /// <summary>v101: a troca por um mais barato depois de atendido ou pago, sem a permissão: vira um recado para a gerência.</summary>
    Task<ResultadoDaAcao> PedirAoGerenteAsync(Guid agendamentoId, Guid? tipoId, CancellationToken ct = default);
}

/// <summary>A troca sobre IServicoDaTrocaDeAtendimento: só tradução (campo vazio vira o erro do campo, sem chamar o motor).</summary>
public sealed class TrocaDeAtendimentoSobreOMotor(IServicoDaTrocaDeAtendimento servico) : ITrocaDeAtendimentoNaTela
{
    public static readonly IReadOnlyDictionary<string, string> Campos = new Dictionary<string, string>
    {
        ["tipo"] = "Tipo", ["valor"] = "Valor", ["motivo"] = "Motivo", ["detalhe"] = "Detalhe",
    };

    public Task<TrocaNaTela?> PrepararAsync(Guid agendamentoId, CancellationToken ct = default) => servico.PrepararAsync(agendamentoId, ct);

    public async Task<TrocaNaResposta> PreverTrocaAsync(Guid agendamentoId, Guid? tipoId, CancellationToken ct = default) =>
        SemTipo(tipoId) ?? Resposta(await servico.PreverTrocaAsync(agendamentoId, tipoId!.Value, ct), "Prévia pronta.");

    public async Task<TrocaNaResposta> TrocarAsync(Guid agendamentoId, Guid? tipoId, CancellationToken ct = default)
    {
        if (SemTipo(tipoId) is { } falta) return falta;
        var r = await servico.TrocarAsync(agendamentoId, tipoId!.Value, ct);
        return Resposta(r, r.Valor is { } p ? $"Atendimento trocado para {p.Para}." : "Atendimento trocado.");
    }

    public async Task<TrocaNaResposta> PreverAjusteAsync(Guid agendamentoId, decimal? valor, CancellationToken ct = default) =>
        SemValor(valor) ?? Resposta(await servico.PreverAjusteAsync(agendamentoId, valor!.Value, ct), "Prévia pronta.");

    public async Task<TrocaNaResposta> AjustarValorAsync(Guid agendamentoId, decimal? valor, MotivoDoAjusteDeValor? motivo, string? detalhe, CancellationToken ct = default)
    {
        if (Traducao.Faltando(
                (valor is null, "Valor", "Informe o valor novo (zero é cortesia)."),
                (motivo is null, "Motivo", "Escolha o motivo: desconto, cortesia, erro de cadastro ou outro."),
                (motivo == MotivoDoAjusteDeValor.Outro && string.IsNullOrWhiteSpace(detalhe), "Detalhe", "Diga o motivo do ajuste.")) is { } falta)
        {
            return new TrocaNaResposta(falta, null);
        }

        return Resposta(await servico.AjustarValorAsync(agendamentoId, valor!.Value, motivo!.Value, detalhe, ct), $"Valor ajustado para {Formato.Dinheiro(valor.Value)}.");
    }

    public async Task<ResultadoDaAcao> PedirAoGerenteAsync(Guid agendamentoId, Guid? tipoId, CancellationToken ct = default) =>
        SemTipo(tipoId)?.Resultado
        ?? Traducao.Criado(await servico.PedirAoGerenteAsync(agendamentoId, tipoId!.Value, ct), "Pedido enviado à gerência: o recado está em Recados.", Campos);

    private static TrocaNaResposta? SemTipo(Guid? tipoId) =>
        tipoId is null ? new TrocaNaResposta(Traducao.Faltando((true, "Tipo", "Escolha o novo atendimento."))!, null) : null;

    private static TrocaNaResposta? SemValor(decimal? valor) =>
        valor is null ? new TrocaNaResposta(Traducao.Faltando((true, "Valor", "Informe o valor novo (zero é cortesia)."))!, null) : null;

    private static TrocaNaResposta Resposta(Resultado<PreviaDaTroca> r, string feito) => new(Traducao.Acao(r, feito, Campos), r.Sucesso ? r.Valor : null);
}
