using CDML.Aplicacao.Financeiro;
using CDML.Dominio.Recepcao;

namespace CDML.Aplicacao.Recepcao;

// v100 (cliente, 01/12/2026): "mudar o atendimento já marcado e mudar o valor". No detalhe do agendamento (Recepção do dia e
// Agenda): "Trocar atendimento" (outro tipo do catálogo, mesmo paciente, dia, hora e profissional; o preço vem de Serviços e
// preços) e "Ajustar valor" (só o valor, com motivo). A regra do dinheiro mora em ServicoDaTrocaDeAtendimento, num lugar só.

/// <summary>Por que o valor mudou sem trocar o atendimento (o motivo obrigatório do "Ajustar valor").</summary>
public enum MotivoDoAjusteDeValor
{
    Desconto = 1,
    Cortesia = 2,
    ErroDeCadastro = 3,
    Outro = 4
}

/// <summary>Um tipo de atendimento que pode entrar no lugar do atual, com o preço da tabela do agendamento (nulo: sem preço).</summary>
public sealed record OpcaoDeTroca(Guid TipoId, string Nome, TipoDeAgendamento Natureza, int DuracaoEmMinutos, decimal? Preco);

/// <summary>O agendamento como o pop-out da troca precisa: quem, quando, o que é hoje, o dinheiro e o que pode.</summary>
/// <param name="Bloqueio">A frase de por que não troca (cancelado, falta, convênio com guia criada); nulo quando troca.</param>
/// <param name="BloqueioDoAjuste">A frase de por que não ajusta o valor (convênio, sem conta, sem permissão); nulo quando ajusta.</param>
public sealed record TrocaNaTela(Guid AgendamentoId, string Paciente, string Profissional, DateOnly Data, TimeOnly Inicio, bool SemHorario, Guid? TipoAtualId,
    string AtendimentoAtual, bool Convenio, decimal? ValorAtual, decimal Pago, string? Bloqueio, string? BloqueioDoAjuste, IReadOnlyList<OpcaoDeTroca> Opcoes);

/// <summary>
/// O que a troca (ou o ajuste) faz com o dinheiro, mostrado antes de confirmar e devolvido depois de gravar. "De" e "Para" são o
/// valor do atendimento antes e depois; "AReceber", o que fica para o balcão cobrar; "ADevolver", o que a recepção devolve ao
/// paciente pelo fluxo de devolução (nada sai sozinho).
/// </summary>
/// <param name="AvisoDoHorario">A duração nova passa do horário (encosta no próximo paciente): só avisa, ninguém é movido.</param>
/// <param name="AvisoDoRepasse">v101: o repasse deste atendimento já foi fechado; a diferença entra como ajuste no próximo repasse.</param>
/// <param name="PedeOGerente">
/// v101: trocar por um mais barato depois de atendido ou pago é desconto: sem a permissão de ajustar o valor, a prévia explica, a
/// troca fica desabilitada e a tela oferece "Pedir ao gerente".
/// </param>
public sealed record PreviaDaTroca(string De, string Para, decimal? ValorDe, decimal? ValorPara, decimal Pago, decimal AReceber, decimal ADevolver, bool Convenio,
    string? Cobertura, string? AvisoDoHorario, string? AvisoDoRepasse = null, string? PedeOGerente = null);

public interface IServicoDaTrocaDeAtendimento
{
    /// <summary>Recepcao.Agendar. O agendamento, os tipos que podem entrar no lugar e o que pode ser feito; nulo: não existe.</summary>
    Task<TrocaNaTela?> PrepararAsync(Guid agendamentoId, CancellationToken ct = default);

    /// <summary>Recepcao.Agendar. A prévia da troca, sem gravar nada ("de R$ X para R$ Y", a receber, a devolver, o horário).</summary>
    Task<Resultado<PreviaDaTroca>> PreverTrocaAsync(Guid agendamentoId, Guid tipoId, CancellationToken ct = default);

    /// <summary>
    /// Recepcao.Agendar. Troca o tipo de atendimento e acerta a conta no mesmo salvar, com a trilha: sem pagamento, a conta vai ao
    /// valor novo; paga e o novo é maior, fica a diferença a receber; paga e o novo é menor, devolve o que devolver (a recepção
    /// registra a devolução). Campos de erro: "tipo", "situacao".
    /// </summary>
    Task<Resultado<PreviaDaTroca>> TrocarAsync(Guid agendamentoId, Guid tipoId, CancellationToken ct = default);

    /// <summary>Recepcao.AjustarValorDoAtendimento. A prévia do ajuste de valor, sem gravar.</summary>
    Task<Resultado<PreviaDaTroca>> PreverAjusteAsync(Guid agendamentoId, decimal valor, CancellationToken ct = default);

    /// <summary>
    /// Recepcao.AjustarValorDoAtendimento. Muda só o valor da conta do atendimento particular, com o motivo (o "Outro" pede a
    /// explicação) e a trilha; o dinheiro segue a mesma regra da troca. Campos de erro: "valor", "motivo", "detalhe".
    /// </summary>
    Task<Resultado<PreviaDaTroca>> AjustarValorAsync(Guid agendamentoId, decimal valor, MotivoDoAjusteDeValor motivo, string? detalhe, CancellationToken ct = default);

    /// <summary>
    /// Recepcao.Agendar. v101: a troca por um mais barato depois de atendido ou pago, sem a permissão de ajustar o valor, vira um
    /// recado para a gerência (com o paciente, o de/para e os valores). Um pedido aberto igual não se repete. Campo de erro: "tipo".
    /// </summary>
    Task<Resultado<Guid>> PedirAoGerenteAsync(Guid agendamentoId, Guid tipoId, CancellationToken ct = default);
}
