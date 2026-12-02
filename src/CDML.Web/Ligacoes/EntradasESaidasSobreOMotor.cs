using CDML.Aplicacao.Recepcao;
using CDML.Dominio.Recepcao;
using CDML.Web.Contratos;
using CDML.Web.Design;

namespace CDML.Web.Ligacoes;

/// <summary>As entradas e saídas do dia sobre IServicoDasEntradasESaidas: só tradução (o campo do motor vira o da tela).</summary>
public sealed class EntradasESaidasSobreOMotor(IServicoDasEntradasESaidas servico) : IEntradasESaidasNaTela
{
    public static readonly IReadOnlyDictionary<string, string> Campos = new Dictionary<string, string>
    {
        ["valor"] = "Valor", ["forma"] = "Forma", ["motivo"] = "Motivo", ["categoria"] = "Categoria", ["data"] = "Valor", ["confirmar"] = "Confirmar",
    };

    public Task<DiaDasEntradasESaidas> DiaAsync(FiltroDoDia filtro, CancellationToken ct = default) => servico.DiaAsync(filtro, ct);

    public Task<IReadOnlyList<CategoriaDeSaida>> CategoriasDeSaidaAsync(CancellationToken ct = default) => servico.CategoriasDeSaidaAsync(ct);

    public async Task<ResultadoDaAcao> LancarSaidaAsync(decimal? valor, FormaNoBalcao? forma, string? motivo, Guid? categoriaId, Guid chave, bool confirmouNegativo = false,
        Guid? agendamentoId = null, CancellationToken ct = default)
    {
        if (Traducao.Faltando(
                (valor is not > 0, "Valor", "Informe o valor da saída (maior que zero)."),
                (forma is null, "Forma", "Escolha a forma: dinheiro, PIX, débito ou crédito."),
                (string.IsNullOrWhiteSpace(motivo), "Motivo", "Diga o motivo da saída (ex.: troco, compra de material, devolução)."),
                (categoriaId is null, "Categoria", "Escolha a categoria da despesa (na dúvida, Outras despesas).")) is { } falta)
        {
            return falta;
        }

        var r = await servico.LancarSaidaAsync(new SaidaInformada(valor!.Value, forma!.Value, motivo!, categoriaId!.Value, chave, confirmouNegativo, agendamentoId), ct);
        return Traducao.Criado(r, $"Saída lançada: {Formato.Dinheiro(valor.Value)} em {RegrasDoBalcao.Nome(forma.Value)}.", Campos);
    }

    public async Task<ResultadoDaAcao> EstornarSaidaAsync(Guid movimentoId, string? motivo, CancellationToken ct = default)
    {
        if (Traducao.Faltando((string.IsNullOrWhiteSpace(motivo), "Motivo", "Diga o motivo: ele fica na trilha.")) is { } falta)
        {
            return falta;
        }

        return Traducao.Criado(await servico.EstornarSaidaAsync(movimentoId, motivo, ct), "Saída desfeita: o valor deixa de contar no que saiu.", Campos);
    }
}
