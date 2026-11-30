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

/// <summary>Serviços e preços: Mostrar ativos/desativados, Excluir, Remover, Reativar, Remover preço e as exceções por profissional.</summary>
public partial class ServicosEPrecos
{
    private static readonly IReadOnlyList<Opcao> Situacoes = [new("ativos", "Ativos"), new("desativados", "Desativados")];

    private async Task TrocarSituacaoAsync(string? valor)
    {
        _inativos = valor == "desativados";
        _pagina = 1;
        CancelarCelula();
        await CarregarAsync();
    }

    /// <summary>v95.1: o menu "…" da linha. Nunca usado: Excluir (apaga). Usado: Remover (desativa). Desativado: Reativar.</summary>
    private IReadOnlyList<AcaoDoMenu> AcoesDaLinha(ServicoNaLista l)
    {
        if (!PodeRemover(l.Chave)) return [];
        if (!l.Ativo)
        {
            return l.Chave.Tipo == TipoDeServico.Pacote ? [] : [new AcaoDoMenu("Reativar", () => ReativarAsync(l.Chave, l.Nome), Chave: "reativar-servico")];
        }

        return l.Usado
            ? [new AcaoDoMenu("Remover…", () => RemoverAsync(l.Chave, l.Nome), Chave: "remover-servico")]
            : [new AcaoDoMenu("Excluir…", () => ExcluirAsync(l.Chave, l.Nome), SemVolta: true, Chave: "excluir-servico")];
    }

    private async Task ExcluirAsync(ChaveDoServico chave, string nome)
    {
        if (_removendo || !await Dialogos.ConfirmarAsync($"Excluir {nome}?", "Não dá para desfazer.", "Excluir", perigo: true)) return;
        _removendo = true;
        try
        {
            var r = await Servico.ExcluirAsync(chave, nome);
            if (r.Ok) Notificacoes.Sucesso(r.Mensagem); else Notificacoes.Erro(r.FraseSemCampo);
            FecharServico();
            await CarregarAsync();
            await CarregarApoioAsync();
        }
        // O menu da linha chama por Func (não EventCallback): a tela se redesenha aqui.
        finally { _removendo = false; StateHasChanged(); }
    }

    private async Task RemoverAsync(ChaveDoServico chave, string nome)
    {
        if (_removendo) return;
        var uso = await Servico.UsoAsync(chave);
        var texto = chave.Tipo == TipoDeServico.Pacote
            ? $"Sai do catálogo e não se vende mais. Quem comprou continua usando ({uso?.Outros ?? 0} venda(s))."
            : $"Sai das listas e do Agendar. {FraseDosAgendamentos(uso?.Agendamentos ?? 0)} Dá para reativar em Mostrar › Desativados.";
        if (!await Dialogos.ConfirmarAsync($"Remover {nome}?", texto, "Remover")) return;
        _removendo = true;
        try
        {
            var r = await Servico.AtivarAsync(chave, false);
            if (r.Ok) Notificacoes.Sucesso($"{nome} removido."); else Notificacoes.Erro(r.FraseSemCampo);
            FecharServico();
            await CarregarAsync();
            await CarregarApoioAsync();
        }
        // O menu da linha chama por Func (não EventCallback): a tela se redesenha aqui.
        finally { _removendo = false; StateHasChanged(); }
    }

    private static string FraseDosAgendamentos(int n) => n switch
    {
        0 => "Nenhum agendamento usa este serviço; o histórico fica.",
        1 => "O 1 agendamento que já tem continua no histórico.",
        _ => $"Os {n} agendamentos que já tem continuam no histórico.",
    };

    private async Task ReativarAsync(ChaveDoServico chave, string nome)
    {
        if (_removendo) return;
        _removendo = true;
        try
        {
            var r = await Servico.AtivarAsync(chave, true);
            if (r.Ok) Notificacoes.Sucesso($"{nome} reativado: volta ao Agendar."); else Notificacoes.Erro(r.FraseSemCampo);
            FecharServico();
            await CarregarAsync();
            await CarregarApoioAsync();
        }
        // O menu da linha chama por Func (não EventCallback): a tela se redesenha aqui.
        finally { _removendo = false; StateHasChanged(); }
    }

    private async Task RemoverPrecoDaCelulaAsync(ServicoNaLista l, ColunaDePreco col, Guid precoId)
    {
        if (_removendo || !await ConfirmarRemocaoDoPrecoAsync(l.Celula(col.ConvenioId)?.Valor, $"{l.Nome} · {col.Nome}")) return;
        _removendo = true;
        try
        {
            var r = await Servico.RemoverPrecoAsync(precoId);
            if (!r.Ok) { _erroDaEdicao = r.FraseSemCampo; return; }
            Notificacoes.Sucesso(r.Mensagem);
            CancelarCelula();
            await CarregarAsync();
        }
        finally { _removendo = false; }
    }

    private async Task RemoverPrecoAsync(ServicoNaTela s, Guid precoId, decimal? valor, string onde)
    {
        if (_removendo || !await ConfirmarRemocaoDoPrecoAsync(valor, onde)) return;
        _removendo = true;
        try
        {
            var r = await Servico.RemoverPrecoAsync(precoId);
            if (r.Ok) Notificacoes.Sucesso(r.Mensagem); else Notificacoes.Erro(r.FraseSemCampo);
            await AbrirChaveAsync(s.Chave);
            await CarregarAsync();
        }
        finally { _removendo = false; }
    }

    private static string OndeDaExcecao(ExcecaoDeProfissional x) => $"{x.Coluna} · {x.Profissional}";

    private Task<bool> ConfirmarRemocaoDoPrecoAsync(decimal? valor, string onde) =>
        Dialogos.ConfirmarAsync($"Remover o preço{(valor is { } v ? $" de {Formato.Dinheiro(v)}" : "")}?",
            $"{onde}. Se nunca foi cobrado, o preço é excluído. Se já foi cobrado, vale até ontem e fica no histórico.", "Remover preço", perigo: true);

    private async Task SalvarExcecaoAsync(ServicoNaTela s)
    {
        if (_excecao is not { } x) return;
        if (!Guid.TryParse(x.Profissional, out var prof))
        {
            _rExcecao = ResultadoDaAcao.Recusado("Nada foi gravado.", new Dictionary<string, string> { ["profissional"] = "Escolha o profissional." });
            return;
        }

        if (x.Valor is null)
        {
            _rExcecao = ResultadoDaAcao.Recusado("Nada foi gravado.", new Dictionary<string, string> { ["preco"] = "Informe o preço." });
            return;
        }

        _rExcecao = await Servico.DefinirPrecoAsync(new DefinicaoDePreco(s.Chave, ColunaDe(x.Coluna), x.Valor, ProfissionalId: prof));
        if (!_rExcecao.Ok) return;
        Notificacoes.Sucesso(_rExcecao.Mensagem);
        _excecao = null;
        await AbrirChaveAsync(s.Chave);
        await CarregarAsync();
    }
}
