using CDML.Aplicacao.Recepcao;
using CDML.Dominio.Recepcao;

namespace CDML.Web.Contratos;

// Caixa simples (dono, 26/11/2026): a tela "Entradas e saídas" (recepcao/caixa). As leituras são as do motor
// (IServicoDasEntradasESaidas); a ação devolve ResultadoDaAcao com os campos "Valor", "Forma", "Motivo" e "Categoria".

public interface IEntradasESaidasNaTela
{
    Task<DiaDasEntradasESaidas> DiaAsync(FiltroDoDia filtro, CancellationToken ct = default);

    Task<IReadOnlyList<CategoriaDeSaida>> CategoriasDeSaidaAsync(CancellationToken ct = default);

    /// <summary>Campo vazio (nulo) vira o erro no próprio campo, sem chamar o motor. A chave (gerada ao abrir o formulário) nunca lança duas vezes.</summary>
    /// <param name="confirmouNegativo">D5: a saída que deixa a forma negativa volta com o erro "Confirmar"; confirmada, entra.</param>
    Task<ResultadoDaAcao> LancarSaidaAsync(decimal? valor, FormaNoBalcao? forma, string? motivo, Guid? categoriaId, Guid chave, bool confirmouNegativo = false,
        Guid? agendamentoId = null, CancellationToken ct = default);

    /// <summary>D5: estorna a saída, com motivo e trilha (quem lançou, nos primeiros minutos; ou quem pode devolver). Campo: "Motivo".</summary>
    Task<ResultadoDaAcao> EstornarSaidaAsync(Guid movimentoId, string? motivo, CancellationToken ct = default);
}
