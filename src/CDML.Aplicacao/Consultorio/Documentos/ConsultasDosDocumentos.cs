using CDML.Aplicacao.Financeiro.Dados;
using CDML.Aplicacao.Portas;
using CDML.Dominio.Cadastros;
using CDML.Dominio.Consultorio;
using CDML.Dominio.Faturamento;
using CDML.Dominio.Financeiro;

namespace CDML.Aplicacao.Consultorio;

/// <summary>
/// As leituras dos documentos, dos modelos e dos atalhos. A regra do prontuário é a do núcleo (<see cref="BaseDoConsultorio"/>):
/// quem não lê o prontuário recebe nulo.
/// </summary>
public sealed class ConsultasDosDocumentos(IDadosDoFinanceiro dados, IUsuarioAtual usuario, IRelogio relogio)
    : BaseDoConsultorio(dados, usuario, relogio), IConsultasDosDocumentos
{
    private const int TrechoMaximo = 160;

    public async Task<ExtrasDoAtendimento?> ExtrasAsync(Guid atendimentoId, CancellationToken ct = default)
    {
        if (!await LeProntuarioInternoAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        var at = await Dados.PrimeiroAsync(Dados.Ler<AtendimentoClinico>().Where(x => x.Id == atendimentoId), ct).ConfigureAwait(false);
        if (at is null)
        {
            return null;
        }

        var (eu, especialidade) = await EuAsync(ct).ConfigureAwait(false);
        var docs = await Dados.ListarAsync(Dados.Ler<DocumentoClinico>().Where(d => d.AtendimentoId == at.Id).OrderBy(d => d.EmitidoEm), ct).ConfigureAwait(false);
        var documentos = new List<DocumentoClinicoNaTela>();
        if (docs.Count > 0)
        {
            var config = await ConfiguracaoAsync(ct).ConfigureAwait(false);
            var (paciente, idade) = await PacienteAsync(at.PacienteId, ct).ConfigureAwait(false);
            var cpf = await CpfDoPacienteAsync(at.PacienteId, ct).ConfigureAwait(false);
            var prof = await Dados.PrimeiroAsync(Dados.Ler<ProfissionalDaClinica>().Where(p => p.Id == at.ProfissionalId), ct).ConfigureAwait(false);
            var autor = await AutorDoRegistroClinico.ResolverAsync(Dados, ct).ConfigureAwait(false);
            documentos.AddRange(docs.Select(d => NaTela(d, paciente, idade, cpf, prof, config, autor)));
        }

        var fichas = await Dados.ListarAsync(Dados.Ler<FichaPreenchida>().Where(f => f.AtendimentoId == at.Id), ct).ConfigureAwait(false);
        var ultima = await Dados.PrimeiroAsync(Dados.Ler<Prescricao>().Where(p => p.PacienteId == at.PacienteId && p.AtendimentoId != at.Id)
            .OrderByDescending(p => p.EmitidaEm), ct).ConfigureAwait(false);
        var (modelos, textos, cids) = eu is { } id ? await DoProfissionalAsync(id, especialidade, ct).ConfigureAwait(false) : ([], [], []);

        // O modelo que já vem escolhido: o do profissional (o último que ele mexeu), senão o da especialidade.
        var sugerido = modelos.GroupBy(m => m.Uso)
            .ToDictionary(g => g.Key, g => (g.FirstOrDefault(m => m.Meu) ?? g.First()).Id);
        return new ExtrasDoAtendimento(at.Id, documentos, textos, modelos, sugerido, fichas.Select(NaTela).ToList(), cids,
            ultima is null ? null : new ReceitaAnterior(ultima.Id, ultima.Itens, ultima.Orientacoes,
                (await AutorDoRegistroClinico.ResolverAsync(Dados, ct).ConfigureAwait(false))(ultima.ProfissionalNome)!, ultima.EmitidaEm));
    }

    public async Task<DocumentoClinicoNaTela?> DocumentoAsync(Guid documentoId, CancellationToken ct = default)
    {
        if (!await LeProntuarioInternoAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        var d = await Dados.PrimeiroAsync(Dados.Ler<DocumentoClinico>().Where(x => x.Id == documentoId), ct).ConfigureAwait(false);
        if (d is null)
        {
            return null;
        }

        RegistrarLeitura(d.PacienteId, OndeFoiLido.Documento, d.Id, $"{RotulosDosDocumentos.Rotulo(d.Tipo)} {d.Codigo}");
        await Dados.SalvarAsync(ct).ConfigureAwait(false);

        var config = await ConfiguracaoAsync(ct).ConfigureAwait(false);
        var (paciente, idade) = await PacienteAsync(d.PacienteId, ct).ConfigureAwait(false);
        var prof = await Dados.PrimeiroAsync(Dados.Ler<ProfissionalDaClinica>().Where(p => p.Id == d.ProfissionalId), ct).ConfigureAwait(false);
        // B51: a folha leva o número e o código de conferência da central de documentos (o que "Conferir documento" aceita), como a
        // receita comum e o atestado; o código de reserva do documento (RC-…) fica só para quando a central não tem o registro.
        var central = await Dados.PrimeiroAsync(Dados.Ler<DocumentoNaCentralDeDocumentos>().Where(c => c.OrigemId == d.Id), ct).ConfigureAwait(false);
        var autorDaFolha = await AutorDoRegistroClinico.ResolverAsync(Dados, ct).ConfigureAwait(false);
        return NaTela(d, paciente, idade, await CpfDoPacienteAsync(d.PacienteId, ct).ConfigureAwait(false), prof, config, autorDaFolha)
            with { NumeroNaCentral = central?.Numero, CodigoDeConferencia = central?.Codigo };
    }

    public async Task<ModelosDoProfissional> ModelosAsync(CancellationToken ct = default)
    {
        if (!Usuario.Pode(PermissoesDoConsultorio.Atender))
        {
            return new ModelosDoProfissional(false, null, null, [], [], []);
        }

        var (eu, especialidade) = await EuAsync(ct).ConfigureAwait(false);
        if (eu is not { } id)
        {
            return new ModelosDoProfissional(false, null, null, [], [], []);
        }

        var nome = await Dados.PrimeiroAsync(Dados.Ler<ProfissionalDaClinica>().Where(p => p.Id == id).Select(p => p.Nome), ct).ConfigureAwait(false);
        var (modelos, textos, cids) = await DoProfissionalAsync(id, especialidade, ct).ConfigureAwait(false);
        return new ModelosDoProfissional(true, nome, especialidade, modelos, textos, cids);
    }

    /// <summary>O documento como a tela e o papel mostram. Uma montagem só (a emissão, a leitura e a reimpressão usam a mesma).</summary>
    internal static DocumentoClinicoNaTela NaTela(DocumentoClinico d, string paciente, int? idade, string? cpf, ProfissionalDaClinica? prof, ConfiguracaoDoFinanceiro config,
        Func<string?, string?>? autor = null) =>
        new(d.Id, d.AtendimentoId, d.Tipo, d.Codigo, d.Titulo, d.Texto, d.Especialidade, d.Cid, d.Itens, paciente, idade, cpf, autor?.Invoke(d.ProfissionalNome) ?? d.ProfissionalNome,
            prof is null ? null : $"{prof.Conselho} {prof.NumeroNoConselho}/{prof.UfDoConselho}",
            ClinicaNoDocumento.De(config), d.Data, d.EmitidoEm);

    public async Task<ClinicaNoDocumento> ClinicaAsync(CancellationToken ct = default) => ClinicaNoDocumento.De(await ConfiguracaoAsync(ct).ConfigureAwait(false));

    /// <summary>
    /// Os documentos e as fichas no histórico do paciente (só para quem lê o prontuário): uma linha por documento e por ficha,
    /// ligada ao atendimento. Chamado pela leitura do histórico do núcleo.
    /// </summary>
    internal static async Task AcrescentarAoHistoricoAsync(IDadosDoFinanceiro dados, Guid pacienteId, List<ItemDoHistorico> itens, CancellationToken ct)
    {
        var autor = await AutorDoRegistroClinico.ResolverAsync(dados, ct).ConfigureAwait(false);
        var docs = await dados.ListarAsync(dados.Ler<DocumentoClinico>().Where(d => d.PacienteId == pacienteId), ct).ConfigureAwait(false);
        itens.AddRange(docs.Select(d => new ItemDoHistorico(TipoNoHistorico.Documento, d.Id, d.AtendimentoId, d.EmitidoEm,
            RotulosDosDocumentos.TituloNoHistorico(d.Tipo, d.Titulo, d.Itens.Count),
            Trecho(d.Tipo == TipoDeDocumentoClinico.ReceitaDeControleEspecial ? string.Join(" · ", d.Itens) : d.Texto), autor(d.ProfissionalNome)!)));

        var fichas = await dados.ListarAsync(
            from f in dados.Ler<FichaPreenchida>()
            join at in dados.Ler<AtendimentoClinico>().Where(a => a.PacienteId == pacienteId) on f.AtendimentoId equals at.Id
            join p in dados.Ler<ProfissionalDaClinica>() on at.ProfissionalId equals p.Id
            select new { F = f, Profissional = p.Nome }, ct).ConfigureAwait(false);
        itens.AddRange(fichas.Select(x => new ItemDoHistorico(TipoNoHistorico.Ficha, x.F.Id, x.F.AtendimentoId, x.F.AlteradaEm,
            $"{RotulosDosDocumentos.Rotulo(x.F.Uso)} · {x.F.ModeloNome}", Trecho(FichaPreenchida.Resumo(x.F.Respostas.Select(r => (r.Rotulo, r.Valor, r.Unidade)))), x.Profissional)));
    }

    private static FichaPreenchidaNaTela NaTela(FichaPreenchida f) =>
        new(f.Id, f.Uso, f.ModeloId, f.ModeloNome, f.Respostas.OrderBy(r => r.Ordem).Select(r => new RespostaNaTela(r.Rotulo, r.Tipo, r.Unidade, r.Valor)).ToList(), f.AlteradaEm);

    private async Task<(IReadOnlyList<ModeloDeFichaNaTela> Modelos, IReadOnlyList<ModeloDeTextoNaTela> Textos, IReadOnlyList<CidFavoritoNaTela> Cids)> DoProfissionalAsync(
        Guid eu, string? especialidade, CancellationToken ct)
    {
        var todos = await Dados.ListarAsync(Dados.Ler<ModeloDeFicha>().Where(m => m.Ativo && (m.ProfissionalId == eu || m.Especialidade != null)), ct).ConfigureAwait(false);
        var modelos = todos.Where(m => m.ServePara(eu, especialidade))
            .OrderByDescending(m => m.ProfissionalId == eu).ThenByDescending(m => m.AlteradoEm)
            .Select(m => new ModeloDeFichaNaTela(m.Id, m.Uso, m.Nome, m.Especialidade, m.ProfissionalId == eu,
                m.Campos.OrderBy(c => c.Ordem).Select(c => new CampoNaTela(c.Rotulo, c.Tipo, c.Unidade)).ToList()))
            .ToList();
        var textos = (await Dados.ListarAsync(Dados.Ler<ModeloDeTexto>().Where(m => m.ProfissionalId == eu && m.Ativo).OrderBy(m => m.Tipo).ThenBy(m => m.Nome), ct).ConfigureAwait(false))
            .Select(m => new ModeloDeTextoNaTela(m.Id, m.Tipo, m.Nome, m.Texto)).ToList();
        var cids = (await Dados.ListarAsync(Dados.Ler<CidFavorito>().Where(c => c.ProfissionalId == eu).OrderBy(c => c.Cid), ct).ConfigureAwait(false))
            .Select(c => new CidFavoritoNaTela(c.Id, c.Cid, c.Descricao)).ToList();
        return (modelos, textos, cids);
    }

    private async Task<(Guid? Id, string? Especialidade)> EuAsync(CancellationToken ct)
    {
        if (await ProfissionalDoUsuarioAsync(ct).ConfigureAwait(false) is not { } eu)
        {
            return (null, null);
        }

        var esp = await Dados.PrimeiroAsync(Dados.Ler<ProfissionalDaClinica>().Where(p => p.Id == eu.Id).Select(p => p.Especialidade), ct).ConfigureAwait(false);
        return (eu.Id, esp);
    }

    private Task<string?> CpfDoPacienteAsync(Guid pacienteId, CancellationToken ct) => CpfAsync(Dados, pacienteId, ct);

    /// <summary>O CPF do paciente, formatado; nulo quando o cadastro não tem.</summary>
    internal static async Task<string?> CpfAsync(IDadosDoFinanceiro dados, Guid pacienteId, CancellationToken ct)
    {
        var doc = await dados.PrimeiroAsync(dados.Ler<Contraparte>().Where(c => c.Id == pacienteId).Select(c => c.Documento), ct).ConfigureAwait(false);
        return doc is null ? null : DocumentoFiscal.Ler(doc).Formatado;
    }

    private static string? Trecho(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto))
        {
            return null;
        }

        var t = texto.Trim().ReplaceLineEndings(" ");
        return t.Length <= TrechoMaximo ? t : string.Concat(t.AsSpan(0, TrechoMaximo - 1), "…");
    }
}
