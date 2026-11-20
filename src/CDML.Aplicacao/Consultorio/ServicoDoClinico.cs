using CDML.Aplicacao.Consultorio.Portas;
using CDML.Aplicacao.Financeiro;
using CDML.Aplicacao.Financeiro.Dados;
using CDML.Aplicacao.Financeiro.Servicos;
using CDML.Aplicacao.Portas;
using CDML.Dominio.Cadastros;
using CDML.Dominio.Consultorio;
using CDML.Dominio.Financeiro;

namespace CDML.Aplicacao.Consultorio;

/// <summary>Os atos do núcleo clínico: alergias e problemas, 2ª via e cancelamento de documento. A trilha nunca leva conteúdo clínico.</summary>
public sealed class ServicoDoClinico(IDadosDoFinanceiro dados, IUsuarioAtual usuario, IRelogio relogio)
    : BaseDoConsultorio(dados, usuario, relogio), IServicoDoClinico
{
    public Task<Resultado<Guid>> AdicionarProblemaAsync(Guid pacienteId, AlergiaOuProblemaInformado informado, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.Atender, async () =>
        {
            ArgumentNullException.ThrowIfNull(informado);
            await ExigirProfissionalAsync(ct).ConfigureAwait(false);
            await ObterAsync(Dados.Ler<Contraparte>().Where(c => c.Id == pacienteId), "Paciente não encontrado: recarregue a tela.", null, ct).ConfigureAwait(false);
            var p = ProblemaDoPaciente.Registrar(pacienteId, informado.Tipo, informado.Descricao, informado.Gravidade, AutorClinico, Agora);
            Dados.Adicionar(p);
            Auditar("consultorio.problema", nameof(Contraparte), pacienteId, informado.Tipo == TipoDeProblema.Alergia ? "Alergia registrada" : "Problema registrado");
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
            return p.Id;
        }, ct);

    public Task<Resultado> ResolverProblemaAsync(Guid problemaId, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.Atender, async () =>
        {
            var p = await ProblemaAsync(problemaId, ct).ConfigureAwait(false);
            p.Resolver(AutorClinico, Agora);
            Auditar("consultorio.problema-resolvido", nameof(Contraparte), p.PacienteId, p.Tipo == TipoDeProblema.Alergia ? "Alergia marcada como resolvida" : "Problema resolvido");
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
        }, ct);

    public Task<Resultado> MarcarEnganoAsync(Guid problemaId, string? motivo, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.Atender, async () =>
        {
            var p = await ProblemaAsync(problemaId, ct).ConfigureAwait(false);
            p.MarcarEngano(motivo, AutorClinico, Agora);
            Auditar("consultorio.problema-engano", nameof(Contraparte), p.PacienteId, "Item da lista de alergias e problemas registrado por engano", p.MotivoDoEngano);
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
        }, ct);

    public Task<Resultado<CopiaDoProntuario>> CopiaDoProntuarioAsync(Guid pacienteId, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.VerProntuario, async () =>
        {
            if (!await LeProntuarioInternoAsync(ct).ConfigureAwait(false))
            {
                throw new SemPermissaoException(FraseSemProfissional);
            }

            if (!await Dados.ExisteAsync(Dados.Ler<Contraparte>().Where(c => c.Id == pacienteId), ct).ConfigureAwait(false))
            {
                throw new NaoEncontradoException("Paciente não encontrado: recarregue a tela.");
            }

            var (paciente, idade) = await PacienteAsync(pacienteId, ct).ConfigureAwait(false);
            var autor = await AutorDoRegistroClinico.ResolverAsync(Dados, ct).ConfigureAwait(false);

            // Leituras uma depois da outra, no mesmo contexto (nunca em paralelo).
            var atendimentos = await Dados.ListarAsync(
                from at in Dados.Ler<AtendimentoClinico>().Where(x => x.PacienteId == pacienteId)
                join ag in Dados.Ler<CDML.Dominio.Recepcao.Agendamento>() on at.AgendamentoId equals ag.Id
                join p in Dados.Ler<CDML.Dominio.Faturamento.ProfissionalDaClinica>() on at.ProfissionalId equals p.Id
                select new { At = at, ag.Tipo, Profissional = p.Nome }, ct).ConfigureAwait(false);
            var adendos = (await Dados.ListarAsync(
                from d in Dados.Ler<AdendoDaEvolucao>()
                join at in Dados.Ler<AtendimentoClinico>().Where(a => a.PacienteId == pacienteId) on d.AtendimentoId equals at.Id
                select d, ct).ConfigureAwait(false)).ToLookup(d => d.AtendimentoId);
            var linhas = atendimentos
                .OrderBy(x => x.At.IniciadoEm ?? x.At.CriadoEm)
                .Select(x => new AtendimentoNaCopia(x.At.IniciadoEm ?? x.At.CriadoEm, CDML.Dominio.Recepcao.Agendamento.Rotulo(x.Tipo), x.Profissional, x.At.Queixa,
                    SinaisEmLinha(x.At), x.At.Evolucao, x.At.Cid, x.At.Finalizado,
                    adendos[x.At.Id].OrderBy(d => d.Em).Select(d => new AdendoNaCopia(d.Em, autor(d.AutorNome)!, d.Texto)).ToList()))
                .ToList();

            var documentos = new List<DocumentoNaCopia>();
            foreach (var r in await Dados.ListarAsync(Dados.Ler<Prescricao>().Where(x => x.PacienteId == pacienteId), ct).ConfigureAwait(false))
            {
                documentos.Add(new DocumentoNaCopia(r.EmitidaEm, "Receita", string.Join("; ", r.Itens) + (r.Orientacoes is { } o ? $". Orientações: {o}" : string.Empty), autor(r.ProfissionalNome)!));
            }

            foreach (var a in await Dados.ListarAsync(Dados.Ler<Atestado>().Where(x => x.PacienteId == pacienteId), ct).ConfigureAwait(false))
            {
                var periodo = a.Dias == 0 ? "período do atendimento" : $"{a.Dias} {(a.Dias == 1 ? "dia" : "dias")}";
                documentos.Add(new DocumentoNaCopia(a.EmitidoEm, "Atestado", periodo + (a.Cid is { } cid ? $" · CID {cid}" : string.Empty), autor(a.ProfissionalNome)!));
            }

            foreach (var e in await Dados.ListarAsync(Dados.Ler<PedidoDeExame>().Where(x => x.PacienteId == pacienteId), ct).ConfigureAwait(false))
            {
                documentos.Add(new DocumentoNaCopia(e.PedidoEm, "Pedido de exame", e.Exame + (e.Indicacao is { } i ? $" · indicação: {i}" : string.Empty), autor(e.ProfissionalNome)!));
            }

            // Os documentos da central (laudo, encaminhamento, termo, controle especial) e as fichas: pelo título e o trecho.
            var outros = new List<ItemDoHistorico>();
            await ConsultasDosDocumentos.AcrescentarAoHistoricoAsync(Dados, pacienteId, outros, ct).ConfigureAwait(false);
            documentos.AddRange(outros.Select(o => new DocumentoNaCopia(o.Em, o.Tipo == TipoNoHistorico.Ficha ? "Ficha" : "Documento", o.Detalhe is { } d ? $"{o.Titulo} · {d}" : o.Titulo, o.Autor)));

            foreach (var x in await Dados.ListarAsync(Dados.Ler<AnexoDoPaciente>().Where(a => a.PacienteId == pacienteId), ct).ConfigureAwait(false))
            {
                documentos.Add(new DocumentoNaCopia(x.EnviadoEm, "Anexo", $"{x.Descricao} ({x.NomeOriginal})", x.EnviadoPorNome));
            }

            var alergias = await Dados.ListarAsync(Dados.Ler<ProblemaDoPaciente>()
                .Where(x => x.PacienteId == pacienteId && x.Tipo == TipoDeProblema.Alergia && x.Situacao == SituacaoDoProblema.Ativo)
                .OrderBy(x => x.RegistradoEm).Select(x => x.Descricao), ct).ConfigureAwait(false);
            var remedios = await Dados.PrimeiroAsync(Dados.Ler<ResumoClinicoDoPaciente>().Where(x => x.Id == pacienteId).Select(x => x.MedicamentosEmUso), ct).ConfigureAwait(false);

            RegistrarLeitura(pacienteId, OndeFoiLido.CopiaDoProntuario, null, "Cópia do prontuário");
            Auditar("consultorio.copia-do-prontuario", nameof(Contraparte), pacienteId, $"Cópia do prontuário gerada ({linhas.Count} atendimentos, {documentos.Count} documentos)");
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
            return new CopiaDoProntuario(pacienteId, paciente, idade, Agora, AutorClinico.Nome, alergias, remedios, linhas, documentos.OrderBy(d => d.Em).ToList());
        }, ct);

    /// <summary>Os sinais aferidos no atendimento numa linha só; nulo quando nada foi aferido.</summary>
    internal static string? SinaisEmLinha(AtendimentoClinico a)
    {
        var br = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");
        var partes = new List<string>();
        if (a.PressaoSistolica is { } ps && a.PressaoDiastolica is { } pd) partes.Add($"PA {ps}/{pd} mmHg");
        if (a.FrequenciaCardiaca is { } fc) partes.Add($"FC {fc} bpm");
        if (a.Temperatura is { } t) partes.Add($"T {t.ToString("0.0", br)} °C");
        if (a.Saturacao is { } sat) partes.Add($"Sat {sat}%");
        if (a.Peso is { } peso) partes.Add($"{peso.ToString("0.#", br)} kg");
        if (a.Altura is { } alt) partes.Add($"{alt} cm");
        return partes.Count == 0 ? null : string.Join(" · ", partes);
    }

    public Task<Resultado<SegundaVia>> SegundaViaAsync(Guid documentoId, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.VerProntuario, async () =>
        {
            await ExigirProfissionalAsync(ct).ConfigureAwait(false);
            var d = await ObterAsync(Dados.Consultar<DocumentoNaCentralDeDocumentos>().Where(x => x.Id == documentoId), "Documento não encontrado: recarregue a tela.", null, ct)
                .ConfigureAwait(false);
            d.ContarSegundaVia();
            RegistrarLeitura(d.PacienteId, OndeFoiLido.Documento, d.Id, $"2ª via {d.Titulo} {d.Numero}");
            Auditar("consultorio.segunda-via", nameof(DocumentoNaCentralDeDocumentos), d.Id, $"2ª via do documento {d.Numero} ({d.Codigo})");
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
            var (paciente, _) = await PacienteAsync(d.PacienteId, ct).ConfigureAwait(false);
            return new SegundaVia(ConsultasDoClinico.NaTela(d, paciente), d.Conteudo + "\n\n2ª via · documento nº " + d.Numero + " · código " + d.Codigo);
        }, ct);

    public Task<Resultado> CancelarDocumentoAsync(Guid documentoId, string? motivo, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.Atender, async () =>
        {
            var d = await ObterAsync(Dados.Consultar<DocumentoNaCentralDeDocumentos>().Where(x => x.Id == documentoId), "Documento não encontrado: recarregue a tela.", null, ct)
                .ConfigureAwait(false);

            // Cancela quem emitiu; a gestão (que vê as leituras do prontuário) também pode, para corrigir o que ficou para trás.
            if (d.EmitidoPorId != Usuario.Id && !Usuario.Pode(PermissoesDoConsultorio.VerLeiturasDoProntuario))
            {
                throw new SemPermissaoException("Só quem emitiu o documento (ou a gestão) cancela.");
            }

            d.Cancelar(motivo, Autor, Agora);
            Auditar("consultorio.documento-cancelado", nameof(DocumentoNaCentralDeDocumentos), d.Id, $"Documento {d.Numero} ({d.Codigo}) cancelado", d.MotivoDoCancelamento);
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
        }, ct);

    private async Task<ProblemaDoPaciente> ProblemaAsync(Guid id, CancellationToken ct)
    {
        await ExigirProfissionalAsync(ct).ConfigureAwait(false);
        return await ObterAsync(Dados.Consultar<ProblemaDoPaciente>().Where(x => x.Id == id), "Item não encontrado: recarregue a tela.", null, ct).ConfigureAwait(false);
    }
}

/// <summary>As leituras do núcleo clínico. Ler o prontuário fica registrado (LGPD).</summary>
public sealed class ConsultasDoClinico(IDadosDoFinanceiro dados, IUsuarioAtual usuario, IRelogio relogio, ICatalogoDeMedicamentos medicamentos)
    : BaseDoConsultorio(dados, usuario, relogio), IConsultasDoClinico
{
    private const int PeriodoMaximoEmDias = 92;

    public async Task<IReadOnlyList<AlergiaOuProblemaNaTela>> ProblemasAsync(Guid pacienteId, CancellationToken ct = default)
    {
        if (!await LeProntuarioInternoAsync(ct).ConfigureAwait(false))
        {
            return [];
        }

        var lista = await Dados.ListarAsync(Dados.Ler<ProblemaDoPaciente>().Where(p => p.PacienteId == pacienteId), ct).ConfigureAwait(false);
        RegistrarLeitura(pacienteId, OndeFoiLido.AlergiasEProblemas, null, "Alergias e problemas");
        await Dados.SalvarAsync(ct).ConfigureAwait(false);
        var autor = await AutorDoRegistroClinico.ResolverAsync(Dados, ct).ConfigureAwait(false);
        return lista.OrderBy(p => p.Situacao).ThenBy(p => p.Tipo).ThenByDescending(p => p.RegistradoEm)
            .Select(p => new AlergiaOuProblemaNaTela(p.Id, p.Tipo, p.Descricao, p.Gravidade, p.Situacao, autor(p.RegistradoPorNome)!, p.RegistradoEm, autor(p.AlteradoPorNome), p.AlteradoEm, p.MotivoDoEngano))
            .ToList();
    }

    public async Task<IReadOnlyList<AlertaDeAlergia>> AlertasDeAlergiaAsync(Guid pacienteId, IReadOnlyList<string> itens, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(itens);
        if (!Usuario.Pode(PermissoesDoConsultorio.Atender) || await ProfissionalDoUsuarioAsync(ct).ConfigureAwait(false) is null)
        {
            return [];
        }

        return await AlergiasQueBatemAsync(Dados, pacienteId, itens, ct).ConfigureAwait(false);
    }

    /// <summary>A regra do alerta sobre o banco, num lugar só (a receita e a tela usam esta).</summary>
    public static async Task<IReadOnlyList<AlertaDeAlergia>> AlergiasQueBatemAsync(IDadosDoFinanceiro dados, Guid pacienteId, IReadOnlyList<string> itens, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dados);
        ArgumentNullException.ThrowIfNull(itens);
        var alergias = await dados.ListarAsync(dados.Ler<ProblemaDoPaciente>()
            .Where(p => p.PacienteId == pacienteId && p.Tipo == TipoDeProblema.Alergia && p.Situacao == SituacaoDoProblema.Ativo), ct).ConfigureAwait(false);
        return itens.SelectMany((item, i) => alergias.Where(a => RegrasDaAlergia.Bate(item, a.Descricao))
            .Select(a => new AlertaDeAlergia(i, item, a.Id, a.Descricao, a.Gravidade))).ToList();
    }

    public Task<IReadOnlyList<MedicamentoNaBusca>> BuscarMedicamentosAsync(string? termo, int limite = 10, CancellationToken ct = default) =>
        Task.FromResult(Usuario.Pode(PermissoesDoConsultorio.Atender) ? medicamentos.Buscar(termo ?? string.Empty, limite) : (IReadOnlyList<MedicamentoNaBusca>)[]);

    public async Task<IReadOnlyList<DocumentoNaCentral>> DocumentosAsync(Guid pacienteId, CancellationToken ct = default)
    {
        if (!await LeProntuarioInternoAsync(ct).ConfigureAwait(false))
        {
            return [];
        }

        var lista = await Dados.ListarAsync(Dados.Ler<DocumentoNaCentralDeDocumentos>().Where(d => d.PacienteId == pacienteId).OrderByDescending(d => d.EmitidoEm), ct)
            .ConfigureAwait(false);
        var (paciente, _) = await PacienteAsync(pacienteId, ct).ConfigureAwait(false);
        var autor = await AutorDoRegistroClinico.ResolverAsync(Dados, ct).ConfigureAwait(false);
        return lista.Select(d => NaTela(d, paciente, autor)).ToList();
    }

    public async Task<ConferenciaDoDocumento?> ConferirAsync(string? codigo, CancellationToken ct = default)
    {
        if (DocumentoNaCentralDeDocumentos.CodigoLimpo(codigo) is not { } c)
        {
            return null;
        }

        var d = await Dados.PrimeiroAsync(Dados.Ler<DocumentoNaCentralDeDocumentos>().Where(x => x.Codigo == c), ct).ConfigureAwait(false);
        if (d is null)
        {
            return null;
        }

        var nome = await Dados.PrimeiroAsync(Dados.Ler<Contraparte>().Where(x => x.Id == d.PacienteId).Select(x => x.Nome), ct).ConfigureAwait(false) ?? string.Empty;
        var autor = await AutorDoRegistroClinico.ResolverAsync(Dados, ct).ConfigureAwait(false);
        return new ConferenciaDoDocumento(d.Tipo, d.Titulo, d.Numero, DateOnly.FromDateTime(d.EmitidoEm.DateTime), autor(d.ProfissionalNome)!,
            DocumentoNaCentralDeDocumentos.Iniciais(nome), d.Situacao, d.CanceladoEm is { } x ? DateOnly.FromDateTime(x.DateTime) : null);
    }

    public async Task<IReadOnlyList<LeituraDoProntuarioNaTela>> LeiturasAsync(FiltroDeLeituras filtro, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filtro);
        ExigirLeitura(PermissoesDoConsultorio.VerLeiturasDoProntuario);
        if (filtro.Ate < filtro.De || filtro.Ate.DayNumber - filtro.De.DayNumber > PeriodoMaximoEmDias)
        {
            throw new Dominio.Financeiro.RegraVioladaException($"Escolha um período de até {PeriodoMaximoEmDias} dias.", "periodo");
        }

        var de = new DateTimeOffset(filtro.De.ToDateTime(TimeOnly.MinValue), Agora.Offset);
        var ate = new DateTimeOffset(filtro.Ate.AddDays(1).ToDateTime(TimeOnly.MinValue), Agora.Offset);
        var q = Dados.Ler<LeituraDoProntuario>().Where(l => l.Em >= de && l.Em < ate);
        if (filtro.PacienteId is { } p)
        {
            q = q.Where(l => l.PacienteId == p);
        }

        if (filtro.UsuarioId is { } u)
        {
            q = q.Where(l => l.UsuarioId == u);
        }

        var linhas = await Dados.ListarAsync(
            from l in q
            join c in Dados.Ler<Contraparte>() on l.PacienteId equals c.Id
            orderby l.Em descending
            select new { L = l, c.Nome }, ct).ConfigureAwait(false);
        return linhas.Select(x => new LeituraDoProntuarioNaTela(x.L.Id, x.L.Em, x.L.UsuarioId, x.L.UsuarioNome, x.L.PacienteId, x.Nome, x.L.Onde, x.L.Detalhe)).ToList();
    }

    internal static DocumentoNaCentral NaTela(DocumentoNaCentralDeDocumentos d, string paciente, Func<string?, string?>? autor = null) =>
        new(d.Id, d.Tipo, d.Titulo, d.Numero, d.Codigo, d.PacienteId, paciente, autor?.Invoke(d.ProfissionalNome) ?? d.ProfissionalNome, d.EmitidoEm, d.Situacao, d.CanceladoEm, d.CanceladoPorNome,
            d.MotivoDoCancelamento, d.SegundasVias, d.OrigemId, d.AtendimentoId);
}
