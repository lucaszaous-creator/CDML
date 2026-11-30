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

/// <summary>Serviços e preços: o Novo serviço e o serviço aberto (abrir, editar e salvar), com os modelos dos formulários.</summary>
public partial class ServicosEPrecos
{
    private static readonly (TipoDeServico Tipo, string Nome, string Apoio, string Icone)[] TiposDoNovo =
    [
        (TipoDeServico.Consulta, "Consulta", "Consulta com o médico", "estetoscopio"),
        (TipoDeServico.Retorno, "Retorno", "Com o próprio preço", "calendario"),
        (TipoDeServico.Exame, "Exame", "Imagem, laboratório, ECG", "material"),
        (TipoDeServico.Sessao, "Procedimento ou sessão", "Terapia, aplicação, curativo", "recurso"),
        (TipoDeServico.Pacote, "Pacote", "Várias sessões, um preço", "lote"),
    ];

    // ─────────── Novo serviço ───────────

    private void AbrirNovo()
    {
        _r = null;
        var tipo = _grupo switch
        {
            GrupoDeServicos.Exames => TipoDeServico.Exame,
            GrupoDeServicos.Sessoes => TipoDeServico.Sessao,
            GrupoDeServicos.Pacotes => TipoDeServico.Pacote,
            _ => TipoDeServico.Consulta,
        };
        _novo = new Novo { Tipo = tipo };
    }

    private void TrocarTipo(Novo n, TipoDeServico tipo)
    {
        n.Tipo = tipo;
        _r = null;
    }

    private void TeclaNosTipos(KeyboardEventArgs e)
    {
        if (_novo is not { } n) return;
        var i = Array.FindIndex(TiposDoNovo, t => t.Tipo == n.Tipo);
        if (e.Key is "ArrowRight" or "ArrowDown") TrocarTipo(n, TiposDoNovo[(i + 1) % TiposDoNovo.Length].Tipo);
        else if (e.Key is "ArrowLeft" or "ArrowUp") TrocarTipo(n, TiposDoNovo[(i + TiposDoNovo.Length - 1) % TiposDoNovo.Length].Tipo);
    }

    private static int? Inteiro(string? texto) => int.TryParse(texto, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    private async Task CriarAsync()
    {
        if (_novo is not { } n) return;
        var precos = n.Precos.Where(p => p.Value is not null && (n.Tipo != TipoDeServico.Pacote || p.Key == ColunaParticular))
            .Select(p => new PrecoInicial(ColunaDe(p.Key), p.Value)).ToList();
        _r = await Servico.CriarAsync(new NovoServico(n.Tipo, n.Nome, Inteiro(n.Duracao), precos,
            Sessoes: Inteiro(n.Sessoes), ValidadeEmDias: Inteiro(n.Validade),
            SessaoDoPacote: Guid.TryParse(n.SessaoDoPacote, out var s) ? new ChaveDoServico(TipoDeServico.Sessao, s) : null));
        if (!_r.Ok) return;
        Notificacoes.Sucesso(n.Tipo == TipoDeServico.Pacote ? _r.Mensagem : $"{n.Nome?.Trim()} criado. Já aparece no Agendar.");
        _grupo = ServicoNaLista.GrupoDe(n.Tipo);
        _novo = null;
        _busca = string.Empty;
        _pagina = 1;
        await CarregarAsync();
        await CarregarApoioAsync();
    }

    private static string ExemploDoNome(TipoDeServico tipo) => tipo switch
    {
        TipoDeServico.Consulta => "Consulta cardiológica",
        TipoDeServico.Retorno => "Retorno",
        TipoDeServico.Exame => "USG de abdome total",
        TipoDeServico.Pacote => "Fisioterapia · 10 sessões",
        _ => "Colocação de DIU",
    };

    private List<Opcao> OpcoesDeSessao()
    {
        var opcoes = new List<Opcao> { new("", "Criar com o nome do pacote") };
        opcoes.AddRange(_sessoes.Select(t => new Opcao(t.TipoId.ToString(), t.Nome)));
        return opcoes;
    }

    // ─────────── O serviço aberto ───────────

    private Task AbrirAsync(ServicoNaLista l) => AbrirChaveAsync(l.Chave);

    private async Task AbrirChaveAsync(ChaveDoServico chave)
    {
        CancelarCelula();
        _r = null;
        _excecao = null;
        _abrindo = true;
        try
        {
            var s = await Servico.AbrirAsync(chave);
            if (s is null)
            {
                Notificacoes.Erro("Este serviço não foi encontrado: recarregue a tela.");
                return;
            }

            Mostrar(s);
            _usoDoAberto = s.Chave.Tipo == TipoDeServico.Geral ? null : await Servico.UsoAsync(chave);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.LogError(ex, "Serviços e preços: serviço não aberto");
            Notificacoes.Erro("Não consegui abrir o serviço. Nada foi alterado; tente de novo.");
        }
        finally { _abrindo = false; }
    }

    private void Mostrar(ServicoNaTela s)
    {
        _aberto = s;
        _edicao = new Edicao
        {
            Nome = s.Nome,
            Duracao = s.DuracaoEmMinutos?.ToString(CultureInfo.InvariantCulture),
            Codigo = s.CodigoDoProcedimento,
            Preparo = s.InstrucoesDePreparo,
            Regiao = s.Mapa?.Regiao, Medida = s.Mapa?.Medida, Unidade = s.Mapa?.Unidade, RefMinima = s.Mapa?.ReferenciaEhMinima ?? false,
            Referencia = s.Mapa?.Referencia?.ToString("0.##", Formato.PtBr),
            Sessoes = s.Sessoes?.ToString(CultureInfo.InvariantCulture),
            Validade = s.ValidadeEmDias?.ToString(CultureInfo.InvariantCulture),
            Precos = s.Precos.ToDictionary(p => Celula(p.ConvenioId), p => p.Valor),
        };
    }

    private void FecharServico()
    {
        _usoDoAberto = null;
        _aberto = null;
        _edicao = null;
        _excecao = null;
        _r = null;
    }

    private string SubtituloDo(ServicoNaTela s)
    {
        if (s.Chave.Tipo == TipoDeServico.Geral) return "Vale para todo o tipo";
        var partes = new List<string> { ServicoDosServicosEPrecos.RotuloDoTipo(s.Chave.Tipo) };
        if (s.Chave.Tipo == TipoDeServico.Pacote && s.Sessoes is { } n) partes.Add($"{n} sessões");
        else if (s.DuracaoEmMinutos is { } d) partes.Add($"{d} min");
        if (!s.Ativo) partes.Add("desativado");
        return string.Join(" · ", partes);
    }

    /// <summary>v95.1: Excluir, Remover e Reativar pedem a permissão de sempre: o cadastro (tipo) ou o preço (pacote). A linha geral não sai.</summary>
    private bool PodeRemover(ChaveDoServico c) => c.Tipo switch { TipoDeServico.Geral => false, TipoDeServico.Pacote => PodePreco, _ => PodeCadastrar };

    private bool PodeRemoverDoHistorico(ServicoNaTela s, PrecoNoHistorico h) =>
        PodePreco && s.Ativo && s.Chave.Tipo != TipoDeServico.Pacote && !h.Corrigido && (h.Ate is null || h.Ate >= DateOnly.FromDateTime(Relogio.Agora.Date));

    /// <summary>
    /// Salva o que mudou: primeiro o cadastro (nome, duração, código…), depois cada preço trocado (uma vigência por coluna). Parou no
    /// primeiro erro: o que já foi salvo fica salvo, e a tela diz o que falta.
    /// </summary>
    private async Task SalvarServicoAsync()
    {
        if (_aberto is not { } s || _edicao is not { } e) return;
        _r = null;
        if (s.Chave.Tipo != TipoDeServico.Geral && (PodeCadastrar || s.Chave.Tipo == TipoDeServico.Pacote))
        {
            var dados = DadosMudados(s, e);
            if (dados is not null)
            {
                var r = await Servico.AlterarAsync(s.Chave, dados);
                if (!r.Ok) { _r = r; return; }
            }
        }

        if (PodePreco)
        {
            var chave = s.Chave;
            if (s.Chave.Tipo == TipoDeServico.Pacote && PacoteMudou(s, e))
            {
                // O pacote trocado é outro pacote no catálogo: o preço vai no novo.
                var reaberto = await Servico.ListarAsync(new FiltroDoCatalogo(e.Nome, GrupoDeServicos.Pacotes));
                chave = reaberto.Linhas.FirstOrDefault(l => l.Ativo && string.Equals(l.Nome, e.Nome?.Trim(), StringComparison.OrdinalIgnoreCase))?.Chave ?? chave;
            }

            foreach (var p in s.Precos.Where(p => s.Chave.Tipo != TipoDeServico.Pacote || p.ConvenioId is null))
            {
                var novo = e.Precos.GetValueOrDefault(Celula(p.ConvenioId));
                if (novo == p.Valor) continue;
                var r = await Servico.DefinirPrecoAsync(new DefinicaoDePreco(chave, p.ConvenioId, novo));
                if (!r.Ok) { _r = Recusa(r, "preco", p.ConvenioId); return; }
            }
        }

        Notificacoes.Sucesso($"{e.Nome?.Trim()} salvo.");
        FecharServico();
        await CarregarAsync();
        await CarregarApoioAsync();
    }

    private static bool PacoteMudou(ServicoNaTela s, Edicao e) =>
        !string.Equals(e.Nome?.Trim(), s.Nome, StringComparison.Ordinal) || Inteiro(e.Sessoes) != s.Sessoes || Inteiro(e.Validade) != s.ValidadeEmDias;

    private ResultadoDaAcao Recusa(ResultadoDaAcao r, string campo, Guid? coluna)
    {
        var nome = Colunas.FirstOrDefault(c => c.ConvenioId == coluna)?.Nome ?? "Particular";
        return ResultadoDaAcao.Recusado(r.Mensagem, new Dictionary<string, string> { [campo] = $"{nome}: {r.FraseSemCampo}" });
    }

    private static DadosDoServico? DadosMudados(ServicoNaTela s, Edicao e)
    {
        string? Mudou(string? novo, string? antes) => string.Equals((novo ?? string.Empty).Trim(), antes ?? string.Empty, StringComparison.Ordinal) ? null : (novo ?? string.Empty).Trim();
        if (s.Chave.Tipo == TipoDeServico.Pacote)
        {
            return PacoteMudou(s, e) ? new DadosDoServico(Nome: e.Nome, Sessoes: Inteiro(e.Sessoes) ?? -1, ValidadeEmDias: Inteiro(e.Validade) ?? -1) : null;
        }

        var duracao = Inteiro(e.Duracao);
        var dados = new DadosDoServico(
            Nome: Mudou(e.Nome, s.Nome),
            DuracaoEmMinutos: duracao != s.DuracaoEmMinutos ? duracao ?? 0 : null,
            CodigoDoProcedimento: Mudou(e.Codigo, s.CodigoDoProcedimento),
            InstrucoesDePreparo: Mudou(e.Preparo, s.InstrucoesDePreparo),
            Mapa: s.Chave.Tipo == TipoDeServico.Exame && MapaMudou(s, e) ? new CDML.Aplicacao.Recepcao.ExameNoMapaDoCorpo(e.Regiao, e.Medida, e.Unidade,
                decimal.TryParse(e.Referencia, NumberStyles.Number, Formato.PtBr, out var refe) ? refe : null, e.RefMinima) : null);
        return dados == new DadosDoServico() ? null : dados;
    }

    private static bool MapaMudou(ServicoNaTela s, Edicao e) =>
        e.Regiao != s.Mapa?.Regiao || (e.Medida ?? "") != (s.Mapa?.Medida ?? "") || (e.Unidade ?? "") != (s.Mapa?.Unidade ?? "") || e.RefMinima != (s.Mapa?.ReferenciaEhMinima ?? false)
        || (e.Referencia ?? "") != (s.Mapa?.Referencia?.ToString("0.##", Formato.PtBr) ?? "");


    private static readonly IReadOnlyList<Opcao> RegioesDoMapa =
        [new("", "Fora do mapa"), new(CDML.Dominio.Consultorio.RegioesDoCorpo.Corpo, "Corpo inteiro (sistêmico, como a glicemia)"),
         .. CDML.Dominio.Consultorio.RegioesDoCorpo.Todas.Select(r => new Opcao(r.Chave, r.Nome))];

    private sealed class Novo
    {
        public TipoDeServico Tipo { get; set; }
        public string? Nome { get; set; }
        public string? Duracao { get; set; } = "30";
        public Dictionary<string, decimal?> Precos { get; } = [];
        public string? Sessoes { get; set; }
        public string? Validade { get; set; } = "90";
        public string? SessaoDoPacote { get; set; }
    }

    private sealed class Edicao
    {
        public string? Nome { get; set; }
        public string? Duracao { get; set; }
        public string? Codigo { get; set; }
        public string? Preparo { get; set; }
        public string? Regiao { get; set; }
        public string? Medida { get; set; }
        public string? Unidade { get; set; }
        public string? Referencia { get; set; }
        public bool RefMinima { get; set; }
        public string? Sessoes { get; set; }
        public string? Validade { get; set; }
        public Dictionary<string, decimal?> Precos { get; set; } = [];
    }

    private sealed class Excecao
    {
        public string? Profissional { get; set; }
        public string Coluna { get; set; } = ColunaParticular;
        public decimal? Valor { get; set; }
    }
}
