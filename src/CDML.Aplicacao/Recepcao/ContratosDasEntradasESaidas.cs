using CDML.Aplicacao.Financeiro;
using CDML.Dominio.Recepcao;

namespace CDML.Aplicacao.Recepcao;

// Caixa simples (dono, 26/11/2026): "apenas entrada e saída, sem isso de caixa; saber o que entrou e quem lançou". A tela "Entradas e
// saídas" (recepcao/caixa) lê o dia e lança a saída por estes contratos (Shared/CDML/caixa-simples/CONTRATOS.md).

public enum TipoDoLancamentoDoDia
{
    Entrada = 1,
    Saida = 2,

    /// <summary>O estorno de uma entrada, no dia em que o financeiro estornou: abate o que entrou (o "Entrou" é líquido).</summary>
    Estorno = 3,
}

/// <summary>Recebido; estorno pedido (a recepção pediu, o financeiro faz); estornado.</summary>
public enum SituacaoDoLancamento
{
    Valido = 1,
    EstornoPedido = 2,
    Estornado = 3,
}

/// <summary>
/// Uma linha da lista do dia. Entrada: o recebimento do balcão ou da venda de pacote (uma linha por forma). Saída: o "Lançar saída".
/// O valor é sempre positivo: o tipo diz se entrou ou saiu.
/// </summary>
public sealed record LancamentoDoDia(
    Guid Id,
    TipoDoLancamentoDoDia Tipo,
    DateTimeOffset Em,
    string Descricao,
    string? Paciente,
    FormaNoBalcao Forma,
    decimal Valor,
    string LancadoPor,
    SituacaoDoLancamento Situacao,
    Guid? RecebimentoId,
    string? Categoria,
    string? NumeroDoComprovante,
    string? Motivo = null,
    Guid? LancadoPorId = null,
    string? MotivoDoDesfazer = null)
{
    /// <summary>
    /// A chave da linha na lista (o @key da tabela). Produção, 01/12/2026: o recibo recebido e devolvido no MESMO dia gera a entrada
    /// e a devolução com o mesmo Id e a mesma forma; "Id:Forma" repetia e o Blazor derrubava a tela. O tipo entra na chave.
    /// </summary>
    public string Chave => $"{Tipo}:{Id}:{Forma}";
}

public sealed record TotalPorForma(FormaNoBalcao Forma, decimal Entrou, decimal Saiu)
{
    public decimal Saldo => Entrou - Saiu;
}

/// <summary>
/// O dia inteiro. Os totais ignoram o filtro (o rodapé da tela e o RDO batem); a lista vem filtrada, da mais nova para a mais antiga.
/// Entrou = as entradas lançadas no dia − os estornos feitos no dia (regra do Chefe, 26/11/2026); Saiu = as saídas não estornadas;
/// Estornado = os estornos feitos no dia (já descontados do Entrou; v99: o total que a tela mostra sem o saldo).
/// </summary>
public sealed record DiaDasEntradasESaidas(
    DateOnly Dia,
    decimal Entrou,
    decimal Saiu,
    decimal Saldo,
    IReadOnlyList<TotalPorForma> PorForma,
    IReadOnlyList<LancamentoDoDia> Lancamentos,
    IReadOnlyList<string> QuemLancou,
    bool Fechado,
    DateTimeOffset? FechadoEm,
    decimal Estornado = 0m);

public sealed record FiltroDoDia(DateOnly Dia, string? QuemLancou = null, FormaNoBalcao? Forma = null);

/// <summary>"Lançar saída": valor, forma, motivo e categoria de despesa. A chave evita o duplo clique.</summary>
/// <param name="ConfirmouNegativo">D5 (teste de uso de 01/12/2026): a saída que deixa a forma negativa no dia só entra confirmada.</param>
/// <param name="AgendamentoId">
/// v101: a devolução ao paciente ligada a um atendimento (a troca por um mais barato depois de pago): o repasse percentual do
/// profissional desconta o devolvido (<see cref="RepasseDaTroca"/>).
/// </param>
public sealed record SaidaInformada(decimal Valor, FormaNoBalcao Forma, string Motivo, Guid CategoriaId, Guid? ChaveDeIdempotencia = null, bool ConfirmouNegativo = false,
    Guid? AgendamentoId = null);

public sealed record CategoriaDeSaida(Guid Id, string Codigo, string Nome);

public interface IServicoDasEntradasESaidas
{
    /// <summary>Recepcao.ReceberNoBalcao ou Financeiro.Ver. O dia inteiro da clínica, com quem lançou cada linha.</summary>
    Task<DiaDasEntradasESaidas> DiaAsync(FiltroDoDia filtro, CancellationToken ct = default);

    /// <summary>As categorias de despesa que aceitam lançamento, "Outras despesas" primeiro.</summary>
    Task<IReadOnlyList<CategoriaDeSaida>> CategoriasDeSaidaAsync(CancellationToken ct = default);

    /// <summary>Recepcao.ReceberNoBalcao. Campos de erro: "valor", "forma", "motivo", "categoria". Devolve o Id do movimento.</summary>
    Task<Resultado<Guid>> LancarSaidaAsync(SaidaInformada saida, CancellationToken ct = default);

    /// <summary>
    /// D5: estorna a saída do balcão (movimento inverso, com motivo e trilha; nada se apaga). Pode quem tem Financeiro.Estornar, ou
    /// quem lançou a saída, nos primeiros <see cref="ServicoDoBalcao.MinutosParaDesfazerSaida"/> minutos. Campo de erro: "motivo".
    /// </summary>
    Task<Resultado<Guid>> EstornarSaidaAsync(Guid movimentoId, string? motivo, CancellationToken ct = default);
}
