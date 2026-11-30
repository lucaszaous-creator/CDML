using System.Globalization;
using CDML.Aplicacao.Cadastros.Servicos;
using CDML.Aplicacao.Recepcao;
using CDML.Web.Contratos;
using CDML.Web.Design;
using CDML.Web.Ligacoes;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using PE = CDML.Aplicacao.Cadastros.Especialidades.PermissoesDasEspecialidades;
using PP = CDML.Aplicacao.Recepcao.PermissoesDoParticular;

namespace CDML.Web.Telas.Configuracao;

// v98, item 10: este código veio da ServicosEPrecos.razor, onde estes analisadores não rodam. Mudá-lo para agradá-los mudaria o
// comportamento, e a divisão é só mudar de arquivo.
#pragma warning disable CA1822, CA1848, CA1859

/// <summary>Serviços e preços (v98, item 10: a tela dividida sem mudar comportamento): a lista, os grupos, a busca e o preço editado na própria célula.</summary>
public partial class ServicosEPrecos
{
    private async Task CarregarApoioAsync()
    {
        try
        {
            _sessoes = (await Marcacao.TiposAsync()).Where(t => t.Natureza == CDML.Dominio.Recepcao.TipoDeAgendamento.Sessao && t.Ativo).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.LogWarning(ex, "Serviços e preços: sessões não lidas"); }
    }

    private Task CarregarAsync() =>
        _lista.CarregarAsync(ct => Servico.ListarAsync(new FiltroDoCatalogo(_busca, _grupo, _inativos, _pagina, SoInativos: _inativos), ct), null, () => Relogio.Agora,
            ex => Log.LogError(ex, "Serviços e preços: lista não lida"));

    private static GrupoDeServicos GrupoDe(string? texto) => texto switch
    {
        "consultas" => GrupoDeServicos.Consultas,
        "exames" => GrupoDeServicos.Exames,
        "sessoes" => GrupoDeServicos.Sessoes,
        "pacotes" => GrupoDeServicos.Pacotes,
        _ => GrupoDeServicos.Todos,
    };

    private static string GrupoNaUrl(GrupoDeServicos g) => g switch
    {
        GrupoDeServicos.Consultas => "consultas",
        GrupoDeServicos.Exames => "exames",
        GrupoDeServicos.Sessoes => "sessoes",
        GrupoDeServicos.Pacotes => "pacotes",
        _ => "todos",
    };

    private IReadOnlyList<Aba> AbasDosGrupos()
    {
        var c = _lista.Dado?.Contagens;
        int? N(GrupoDeServicos g) => c?.GetValueOrDefault(g);
        return
        [
            new("todos", "Todos", N(GrupoDeServicos.Todos)),
            new("consultas", "Consultas", N(GrupoDeServicos.Consultas)),
            new("exames", "Exames", N(GrupoDeServicos.Exames)),
            new("sessoes", "Procedimentos e sessões", N(GrupoDeServicos.Sessoes)),
            new("pacotes", "Pacotes", N(GrupoDeServicos.Pacotes)),
        ];
    }

    private IReadOnlyList<AcaoDoMenu> MaisAcoes()
    {
        var acoes = new List<AcaoDoMenu>
        {
            new("Ajustes do balcão", () => { Nav.NavigateTo("configuracao/a-clinica/recebimentos"); return Task.CompletedTask; }, Chave: "ajustes-do-balcao"),
        };
        return acoes;
    }

    private async Task TrocarGrupoAsync(string id)
    {
        _grupo = GrupoDe(id);
        _pagina = 1;
        CancelarCelula();
        await CarregarAsync();
    }

    private async Task BuscarAsync(string texto)
    {
        _busca = texto ?? string.Empty;
        _pagina = 1;
        CancelarCelula();
        await CarregarAsync();
    }

    private Task LimparBuscaAsync() => BuscarAsync(string.Empty);

    private async Task TrocarPaginaAsync(int pagina)
    {
        _pagina = pagina;
        CancelarCelula();
        await CarregarAsync();
    }

    private static string Celula(Guid? convenioId) => convenioId is { } id ? id.ToString() : ColunaParticular;

    private static Guid? ColunaDe(string? celula) => Guid.TryParse(celula, out var id) ? id : null;

    private static string Apoio(ServicoNaLista l)
    {
        var partes = new List<string>
        {
            l.Chave.Tipo switch
            {
                TipoDeServico.Geral => "Vale para todo o tipo",
                var t => ServicoDosServicosEPrecos.RotuloDoTipo(t),
            },
        };
        if (l.Chave.Tipo == TipoDeServico.Pacote)
        {
            if (l.Sessoes is { } n) partes.Add($"{n} sessões");
            if (l.ValidadeEmDias is { } v) partes.Add($"vale {v} dias");
        }
        else
        {
            if (l.DuracaoEmMinutos is { } d) partes.Add($"{d} min");
        }

        return string.Join(" · ", partes);
    }

    private static string RotuloDaCelula(ServicoNaLista l, ColunaDePreco col, PrecoNaCelula c) =>
        c.Valor is { } v ? $"Preço de {l.Nome} no {col.Nome}: {Formato.Dinheiro(v)}. Trocar" : $"Pôr o preço de {l.Nome} no {col.Nome}";

    private static IReadOnlyDictionary<string, object> AtributosDa(ServicoNaLista l) =>
        new Dictionary<string, object> { ["data-linha"] = l.Chave.ToString(), ["data-ativo"] = l.Ativo, ["data-tipo"] = l.Chave.Tipo.ToString().ToLowerInvariant() };

    // ─────────── A célula ───────────

    private bool EmEdicao(ServicoNaLista l, ColunaDePreco col) => _celula is { } c && c.Chave == l.Chave && c.Coluna == col.ConvenioId;

    private void EditarCelula(ServicoNaLista l, ColunaDePreco col, PrecoNaCelula c)
    {
        if (!PodePreco) return;
        _celula = (l.Chave, col.ConvenioId);
        _valorDaEdicao = c.Valor;
        _valorOriginal = c.Valor;
        _erroDaEdicao = null;
        _naoLeu = false;
        _focarEdicao = true;
    }

    private void CancelarCelula()
    {
        // QA v93: o foco volta ao botão da mesma célula (Esc, × e depois de salvar), nunca ao body.
        if (_celula is { } aberta) _focarCelula = $"[data-linha=\"{aberta.Chave}\"] [data-celula=\"{Celula(aberta.Coluna)}\"] .preco-celula";
        _celula = null;
        _naoLeu = false;
        _erroDaEdicao = null;
        _gravando = false;
    }

    private void TeclaNaEdicao(KeyboardEventArgs e)
    {
        if (e.Key == "Escape") CancelarCelula();
    }

    /// <summary>
    /// CI da v93: o Enter grava ao SOLTAR a tecla. O campo de dinheiro entrega o valor no "change", que o navegador dispara depois do
    /// keydown do Enter: gravando no keydown, a célula gravava o valor de antes (vazia: fechava sem gravar; com preço: o preço antigo).
    /// </summary>
    private async Task SoltouNaEdicaoAsync(KeyboardEventArgs e)
    {
        if (e.Key == "Enter") await SalvarCelulaAsync();
    }

    private async Task SalvarCelulaAsync()
    {
        // QA v93: "abc" não é "apagou". O campo que não leu o valor já mostra a frase; nada é gravado nem perguntado.
        if (_celula is not { } c || _gravando || _naoLeu) return;
        if (_valorDaEdicao is null && _valorOriginal is not null
            && !await Dialogos.ConfirmarAsync("Tirar o preço?", "A recepção passa a ver “sem preço” para este serviço nesta coluna.", "Tirar o preço"))
        {
            return;
        }

        if (_valorDaEdicao is null && _valorOriginal is null) { CancelarCelula(); return; }
        _gravando = true;
        try
        {
            var r = await Servico.DefinirPrecoAsync(new DefinicaoDePreco(c.Chave, c.Coluna, _valorDaEdicao));
            if (!r.Ok)
            {
                _erroDaEdicao = r.FraseSemCampo;
                return;
            }

            Notificacoes.Sucesso(_valorDaEdicao is null ? "Preço tirado." : "Preço salvo. Vale desde hoje.");
            CancelarCelula();
            await CarregarAsync();
        }
        finally { _gravando = false; }
    }
}
