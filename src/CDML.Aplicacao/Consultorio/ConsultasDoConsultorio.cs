using CDML.Aplicacao.Financeiro.Dados;
using CDML.Aplicacao.Portas;
using CDML.Aplicacao.Recepcao;
using CDML.Dominio.Cadastros;
using CDML.Dominio.Consultorio;
using CDML.Dominio.Faturamento;
using CDML.Dominio.Financeiro;
using CDML.Dominio.Recepcao;

namespace CDML.Aplicacao.Consultorio;

/// <summary>
/// As leituras do consultório e da ficha do paciente. A regra do prontuário (LGPD) mora em <see cref="BaseDoConsultorio"/>:
/// quem não lê o prontuário recebe nulo (atendimento, anexo) ou a versão administrativa (histórico).
/// </summary>
public sealed class ConsultasDoConsultorio(IDadosDoFinanceiro dados, IUsuarioAtual usuario, IRelogio relogio, IArmazenamentoDeArquivos arquivos)
    : BaseDoConsultorio(dados, usuario, relogio), IConsultasDoConsultorio
{
    private const int TrechoMaximo = 160;

    public Task<bool> LeProntuarioAsync(CancellationToken ct = default) => LeProntuarioInternoAsync(ct);

    public async Task<FilaDoConsultorio> FilaAsync(CancellationToken ct = default)
    {
        ExigirLeitura(PermissoesDoConsultorio.Atender);
        var hoje = Hoje;
        var vista = await EmVistaAsync(ct).ConfigureAwait(false);
        if (vista.Nenhum)
        {
            return new FilaDoConsultorio(false, null, null, hoje, []);
        }

        var doProfissional = vista.ProfissionalId;
        var nomes = await Dados.ListarAsync(Dados.Ler<ProfissionalDaClinica>().Select(x => new { x.Id, x.Nome }), ct).ConfigureAwait(false);
        var nomeDe = nomes.ToDictionary(x => x.Id, x => x.Nome);
        var linhas = await Dados.ListarAsync(
            from a in Dados.Ler<Agendamento>().Where(a => (doProfissional == null || a.ProfissionalId == doProfissional) && a.Data == hoje && a.ChegouEm != null
                && (a.Situacao == SituacaoDoAgendamento.Chegou || a.Situacao == SituacaoDoAgendamento.EmAtendimento || a.Situacao == SituacaoDoAgendamento.Atendido))
            join c in Dados.Ler<Contraparte>() on a.PacienteId equals c.Id
            join f in Dados.Ler<Paciente>() on a.PacienteId equals f.Id into fichas
            from f in fichas.DefaultIfEmpty()
            join at in Dados.Ler<AtendimentoClinico>() on a.Id equals at.AgendamentoId into ats
            from at in ats.DefaultIfEmpty()
            join tr in Dados.Ler<TriagemDoAtendimento>() on a.Id equals tr.AgendamentoId into trs
            from tr in trs.DefaultIfEmpty()
            select new
            {
                A = a, c.Nome, NomeSocial = f == null ? null : f.NomeSocial, Nascimento = f == null ? null : f.DataDeNascimento, At = at,
                Risco = tr == null ? (ClassificacaoDeRisco?)null : tr.Classificacao,
            }, ct).ConfigureAwait(false);

        var convenios = await NomesDosConveniosAsync(ct).ConfigureAwait(false);
        var comSala = linhas.Where(l => l.A.SalaId is not null).Select(l => l.A.SalaId!.Value).Distinct().ToList();
        var salas = comSala.Count == 0 ? [] : (await Dados.ListarAsync(Dados.Ler<SalaDeAtendimento>().Where(s => comSala.Contains(s.Id)).Select(s => new { s.Id, s.Nome }), ct)
            .ConfigureAwait(false)).ToDictionary(s => s.Id, s => s.Nome);
        var agora = Agora;
        var resultado = linhas
            .Select(l =>
            {
                var a = l.A;
                var situacao = Situacao(a, l.At);
                var ate = a.ChamadoEm ?? (situacao == SituacaoDoAtendimentoClinico.Aguardando ? agora : a.AtendimentoIniciadoEm ?? agora);
                var espera = Math.Max(0, (int)(ate - a.ChegouEm!.Value).TotalMinutes);
                return new LinhaDaFilaDoConsultorio(a.Id, l.At?.Id, a.PacienteId, Paciente.NomeParaChamar(l.Nome, l.NomeSocial),
                    l.Nascimento is { } n ? Paciente.Idade(n, hoje) : null, a.Inicio, a.SemHorario, Agendamento.Rotulo(a.Tipo), a.ConvenioId is null,
                    a.ConvenioId is { } cv ? convenios.GetValueOrDefault(cv) : null, situacao, a.ChegouEm.Value, l.At?.ChamadoEm ?? a.ChamadoEm, a.Chamadas,
                    a.SalaId is { } s ? salas.GetValueOrDefault(s) : null, espera,
                    (int)RegrasDaFila.Nivel(l.Nascimento, a.Prioridade, hoje), RegrasDaFila.Motivos(l.Nascimento, a.Prioridade, hoje), l.Risco,
                    nomeDe.GetValueOrDefault(a.ProfissionalId), vista.EhDoUsuario(a.ProfissionalId));
            })

            // Primeiro quem está com o profissional, depois quem foi chamado, quem espera (prioridade legal e chegada), e os finalizados por último.
            .OrderBy(l => Ordem(l.Situacao)).ThenBy(l => l.Classificacao ?? ClassificacaoDeRisco.NaoUrgente).ThenByDescending(l => l.NivelDePrioridade).ThenBy(l => l.ChegouEm)
            .ToList();
        return new FilaDoConsultorio(true, vista.ProfissionalId, vista.Todos ? "Todos os profissionais" : vista.Nome, hoje, resultado, vista.Todos);
    }

    public async Task<AtendimentoNaTela?> AtendimentoAsync(Guid atendimentoId, CancellationToken ct = default)
    {
        if (!await LeProntuarioInternoAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        // Quem vê o consultório de todos (o Master) lê sem ser profissional: só escreve quem atendeu (PodeEscrever abaixo).
        var eu = await ProfissionalDoUsuarioAsync(ct).ConfigureAwait(false);
        var at = await Dados.PrimeiroAsync(Dados.Ler<AtendimentoClinico>().Where(x => x.Id == atendimentoId), ct).ConfigureAwait(false);
        if (at is null)
        {
            return null;
        }

        RegistrarLeitura(at.PacienteId, OndeFoiLido.Atendimento, at.Id, "Atendimento");
        await Dados.SalvarAsync(ct).ConfigureAwait(false);
        var a = await Dados.PrimeiroAsync(Dados.Ler<Agendamento>().Where(x => x.Id == at.AgendamentoId), ct).ConfigureAwait(false);
        var (paciente, idade) = await PacienteAsync(at.PacienteId, ct).ConfigureAwait(false);
        var prof = await Dados.PrimeiroAsync(Dados.Ler<ProfissionalDaClinica>().Where(p => p.Id == at.ProfissionalId), ct).ConfigureAwait(false);
        var convenios = await NomesDosConveniosAsync(ct).ConfigureAwait(false);
        var config = await ConfiguracaoAsync(ct).ConfigureAwait(false);

        var adendos = await Dados.ListarAsync(Dados.Ler<AdendoDaEvolucao>().Where(x => x.AtendimentoId == at.Id).OrderBy(x => x.Em), ct).ConfigureAwait(false);
        var prescricoes = await Dados.ListarAsync(Dados.Ler<Prescricao>().Where(x => x.AtendimentoId == at.Id).OrderBy(x => x.EmitidaEm), ct).ConfigureAwait(false);
        var atestados = await Dados.ListarAsync(Dados.Ler<Atestado>().Where(x => x.AtendimentoId == at.Id).OrderBy(x => x.EmitidoEm), ct).ConfigureAwait(false);
        var exames = await Dados.ListarAsync(Dados.Ler<PedidoDeExame>().Where(x => x.AtendimentoId == at.Id).OrderBy(x => x.PedidoEm), ct).ConfigureAwait(false);
        var anexos = await Dados.ListarAsync(Dados.Ler<AnexoDoPaciente>().Where(x => x.AtendimentoId == at.Id).OrderBy(x => x.EnviadoEm), ct).ConfigureAwait(false);
        var autor = await AutorDoRegistroClinico.ResolverAsync(Dados, ct).ConfigureAwait(false);

        return new AtendimentoNaTela(
            at.Id, at.AgendamentoId, at.PacienteId, paciente, idade, prof?.Nome ?? "Profissional", a?.Data ?? DateOnly.FromDateTime(at.CriadoEm.DateTime),
            a is null ? "Consulta" : Agendamento.Rotulo(a.Tipo), a?.ConvenioId is null, a?.ConvenioId is { } cv ? convenios.GetValueOrDefault(cv) : null,
            at.Situacao, at.ChamadoEm, at.IniciadoEm, at.FinalizadoEm, at.Queixa, at.Anamnese, ParaTela(at), at.Evolucao, at.Cid, at.EvolucaoAlteradaEm,
            adendos.Select(x => new AdendoNaTela(x.Id, x.Texto, autor(x.AutorNome)!, x.Em)).ToList(),
            prescricoes.Select(x => new PrescricaoNaTela(x.Id, x.Itens, x.Orientacoes, autor(x.ProfissionalNome)!, x.EmitidaEm, RegistroNoConselho(prof))).ToList(),
            atestados.Select(x => AtestadoNaTela(x, paciente, prof, config, autor)).ToList(),
            exames.Select(x => new PedidoDeExameNaTela(x.Id, x.Exame, x.Indicacao, x.EmParceria, x.PedidoEmParceriaId, autor(x.ProfissionalNome)!, x.PedidoEm, RegistroNoConselho(prof))).ToList(),
            anexos.Select(ParaTela).ToList(),
            !at.Finalizado && eu is { } meu && at.ProfissionalId == meu.Id && Usuario.Pode(PermissoesDoConsultorio.Atender),
            a is null ? [] : RegrasDaFila.ParaQuemPrescreve(a.Prioridade));
    }

    public async Task<HistoricoDoPaciente?> HistoricoAsync(Guid pacienteId, CancellationToken ct = default)
    {
        var prontuario = await LeProntuarioInternoAsync(ct).ConfigureAwait(false);
        if (!prontuario && !Usuario.Pode(PermissoesDaRecepcao.Ver))
        {
            throw new UnauthorizedAccessException(FraseSemPermissao(PermissoesDoConsultorio.VerProntuario));
        }

        if (!await Dados.ExisteAsync(Dados.Ler<Contraparte>().Where(c => c.Id == pacienteId), ct).ConfigureAwait(false))
        {
            return null;
        }

        var (paciente, _) = await PacienteAsync(pacienteId, ct).ConfigureAwait(false);

        // O que todos veem: os atendimentos (atendido na recepção ou com atendimento aberto no consultório), com data e profissional.
        var atendidos = await Dados.ListarAsync(
            from a in Dados.Ler<Agendamento>().Where(a => a.PacienteId == pacienteId)
            join p in Dados.Ler<ProfissionalDaClinica>() on a.ProfissionalId equals p.Id
            join at in Dados.Ler<AtendimentoClinico>() on a.Id equals at.AgendamentoId into ats
            from at in ats.DefaultIfEmpty()
            where a.Situacao == SituacaoDoAgendamento.Atendido || at != null
            select new { A = a, Profissional = p.Nome, At = at }, ct).ConfigureAwait(false);

        var itens = new List<ItemDoHistorico>();
        foreach (var x in atendidos)
        {
            var em = x.At?.FinalizadoEm ?? x.A.AtendidoEm ?? x.At?.IniciadoEm ?? x.A.ChegouEm ?? x.A.CriadoEm;
            var titulo = $"{Agendamento.Rotulo(x.A.Tipo)} com {x.Profissional}" + (x.At is { Finalizado: false } ? " · em aberto" : string.Empty);
            itens.Add(new ItemDoHistorico(TipoNoHistorico.Atendimento, x.A.Id, x.At?.Id, em, titulo, prontuario ? Trecho(x.At?.Evolucao) : null, x.Profissional));
        }

        ResumoClinico? resumo = null;
        if (prontuario)
        {
            await AcrescentarProntuarioAsync(pacienteId, itens, ct).ConfigureAwait(false);
            var r = await Dados.PrimeiroAsync(Dados.Ler<ResumoClinicoDoPaciente>().Where(x => x.Id == pacienteId), ct).ConfigureAwait(false);
            var ultima = atendidos.Where(x => x.A.Situacao == SituacaoDoAgendamento.Atendido || x.At is { Finalizado: true })
                .OrderByDescending(x => x.A.Data).ThenByDescending(x => x.A.Inicio).FirstOrDefault();
            // As alergias vêm da lista estruturada (as ativas); o texto livre antigo virou um item dela na migração.
            var alergias = await Dados.ListarAsync(Dados.Ler<ProblemaDoPaciente>()
                .Where(x => x.PacienteId == pacienteId && x.Tipo == TipoDeProblema.Alergia && x.Situacao == SituacaoDoProblema.Ativo)
                .OrderBy(x => x.RegistradoEm).Select(x => x.Descricao), ct).ConfigureAwait(false);
            resumo = new ResumoClinico(ultima?.A.Data, ultima?.Profissional, alergias.Count == 0 ? null : string.Join("; ", alergias), r?.MedicamentosEmUso,
                r?.AtualizadoEm, r?.AtualizadoPorNome);
            RegistrarLeitura(pacienteId, OndeFoiLido.Historico, null, "Histórico");
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
        }

        return new HistoricoDoPaciente(pacienteId, paciente, prontuario, resumo, itens.OrderByDescending(i => i.Em).ToList());
    }

    public async Task<IReadOnlyList<AnexoNaTela>> AnexosAsync(Guid pacienteId, CancellationToken ct = default)
    {
        if (!await LeProntuarioInternoAsync(ct).ConfigureAwait(false))
        {
            return [];
        }

        var lista = await Dados.ListarAsync(Dados.Ler<AnexoDoPaciente>().Where(a => a.PacienteId == pacienteId).OrderByDescending(a => a.EnviadoEm), ct).ConfigureAwait(false);
        return lista.Select(ParaTela).ToList();
    }

    public async Task<ArquivoDoAnexo?> AbrirAnexoAsync(Guid anexoId, CancellationToken ct = default)
    {
        if (!await LeProntuarioInternoAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        var a = await Dados.PrimeiroAsync(Dados.Ler<AnexoDoPaciente>().Where(x => x.Id == anexoId), ct).ConfigureAwait(false);
        if (a is null)
        {
            return null;
        }

        RegistrarLeitura(a.PacienteId, OndeFoiLido.Anexo, a.Id, "Anexo");
        await Dados.SalvarAsync(ct).ConfigureAwait(false);
        var conteudo = await arquivos.AbrirAsync(a.Chave, ct).ConfigureAwait(false);
        return conteudo is null ? null : new ArquivoDoAnexo(conteudo, a.NomeOriginal, a.TipoDeConteudo);
    }

    public async Task<IReadOnlyList<ModeloDePrescricaoNaTela>> ModelosAsync(CancellationToken ct = default)
    {
        if (!Usuario.Pode(PermissoesDoConsultorio.Atender) || await ProfissionalDoUsuarioAsync(ct).ConfigureAwait(false) is not { } eu)
        {
            return [];
        }

        var lista = await Dados.ListarAsync(Dados.Ler<ModeloDePrescricao>().Where(m => m.ProfissionalId == eu.Id && m.Ativo).OrderBy(m => m.Nome), ct).ConfigureAwait(false);
        return lista.Select(m => new ModeloDePrescricaoNaTela(m.Id, m.Nome, m.Itens, m.Orientacoes)).ToList();
    }

    public async Task<IReadOnlyList<ExameParaEncaminhar>> ExamesParaEncaminharAsync(CancellationToken ct = default)
    {
        ExigirLeitura(PermissoesDaRecepcao.Ver);
        var linhas = await Dados.ListarAsync(
            from p in Dados.Ler<PedidoDeExame>().Where(p => p.PedidoEmParceriaId == null && p.EmParceria)
            join c in Dados.Ler<Contraparte>() on p.PacienteId equals c.Id
            join f in Dados.Ler<Paciente>() on p.PacienteId equals f.Id into fichas
            from f in fichas.DefaultIfEmpty()
            orderby p.PedidoEm
            select new { p.Id, p.PacienteId, c.Nome, NomeSocial = f == null ? null : f.NomeSocial, p.Exame, p.EmParceria, p.ProfissionalNome, p.PedidoEm }, ct).ConfigureAwait(false);
        return linhas.Select(l => new ExameParaEncaminhar(l.Id, l.PacienteId, Paciente.NomeParaChamar(l.Nome, l.NomeSocial), l.Exame, l.EmParceria, l.ProfissionalNome, l.PedidoEm)).ToList();
    }

    /// <summary>O atestado como a tela e o papel mostram. Uma montagem só (a emissão e a leitura usam a mesma).</summary>
    internal static AtestadoNaTela AtestadoNaTela(Atestado e, string paciente, ProfissionalDaClinica? prof, ConfiguracaoDoFinanceiro config,
        Func<string?, string?>? autor = null) =>
        new(e.Id, e.Codigo, paciente, e.Data, e.Dias, e.Cid, e.Observacao, autor?.Invoke(e.ProfissionalNome) ?? e.ProfissionalNome, RegistroNoConselho(prof),
            config.NomeDaClinica ?? config.RazaoSocial ?? "Clínica", e.EmitidoEm);

    /// <summary>O registro no conselho como vai no papel ("CRM 123/RJ"). Um lugar só para atestado, receita e pedido de exame (B34).</summary>
    internal static string? RegistroNoConselho(ProfissionalDaClinica? prof) =>
        prof is null ? null : $"{prof.Conselho} {prof.NumeroNoConselho}/{prof.UfDoConselho}";

    private async Task AcrescentarProntuarioAsync(Guid pacienteId, List<ItemDoHistorico> itens, CancellationToken ct)
    {
        var autor = await AutorDoRegistroClinico.ResolverAsync(Dados, ct).ConfigureAwait(false);
        var adendos = await Dados.ListarAsync(
            from d in Dados.Ler<AdendoDaEvolucao>()
            join at in Dados.Ler<AtendimentoClinico>().Where(a => a.PacienteId == pacienteId) on d.AtendimentoId equals at.Id
            select d, ct).ConfigureAwait(false);
        itens.AddRange(adendos.Select(d => new ItemDoHistorico(TipoNoHistorico.Adendo, d.Id, d.AtendimentoId, d.Em, "Adendo à evolução", Trecho(d.Texto), autor(d.AutorNome)!)));

        var prescricoes = await Dados.ListarAsync(Dados.Ler<Prescricao>().Where(p => p.PacienteId == pacienteId), ct).ConfigureAwait(false);
        itens.AddRange(prescricoes.Select(p => new ItemDoHistorico(TipoNoHistorico.Prescricao, p.Id, p.AtendimentoId, p.EmitidaEm,
            $"Prescrição ({p.Itens.Count} {(p.Itens.Count == 1 ? "item" : "itens")})", Trecho(string.Join(" · ", p.Itens)), autor(p.ProfissionalNome)!)));

        var atestados = await Dados.ListarAsync(Dados.Ler<Atestado>().Where(a => a.PacienteId == pacienteId), ct).ConfigureAwait(false);
        itens.AddRange(atestados.Select(a => new ItemDoHistorico(TipoNoHistorico.Atestado, a.Id, a.AtendimentoId, a.EmitidoEm,
            a.Dias == 0 ? "Atestado (período do atendimento)" : $"Atestado de {a.Dias} {(a.Dias == 1 ? "dia" : "dias")}", a.Cid, autor(a.ProfissionalNome)!)));

        var exames = await Dados.ListarAsync(Dados.Ler<PedidoDeExame>().Where(p => p.PacienteId == pacienteId), ct).ConfigureAwait(false);
        itens.AddRange(exames.Select(p => new ItemDoHistorico(TipoNoHistorico.PedidoDeExame, p.Id, p.AtendimentoId, p.PedidoEm, $"Exame: {p.Exame}", Trecho(p.Indicacao), autor(p.ProfissionalNome)!)));

        var anexos = await Dados.ListarAsync(Dados.Ler<AnexoDoPaciente>().Where(a => a.PacienteId == pacienteId), ct).ConfigureAwait(false);
        itens.AddRange(anexos.Select(a => new ItemDoHistorico(TipoNoHistorico.Anexo, a.Id, a.AtendimentoId,
            a.DataDoDocumento is { } d ? new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), a.EnviadoEm.Offset) : a.EnviadoEm,
            $"{RotulosDoConsultorio.Rotulo(a.Tipo)}: {a.Descricao}", a.NomeOriginal, a.EnviadoPorNome)));

        // v8: os documentos novos (laudo, encaminhamento, termo, controle especial) e as fichas estruturadas.
        await ConsultasDosDocumentos.AcrescentarAoHistoricoAsync(Dados, pacienteId, itens, ct).ConfigureAwait(false);
    }

    private static AnexoNaTela ParaTela(AnexoDoPaciente a) =>
        new(a.Id, a.Tipo, a.Descricao, a.DataDoDocumento, a.NomeOriginal, a.TipoDeConteudo, a.Tamanho, a.EnviadoPorNome, a.EnviadoEm, a.AtendimentoId);

    /// <summary>A situação na fila: a do atendimento clínico, quando existe; senão, a do agendamento.</summary>
    internal static SituacaoDoAtendimentoClinico Situacao(Agendamento a, AtendimentoClinico? at) => at?.Situacao ?? a.Situacao switch
    {
        SituacaoDoAgendamento.Atendido => SituacaoDoAtendimentoClinico.Finalizado,
        SituacaoDoAgendamento.EmAtendimento => SituacaoDoAtendimentoClinico.EmAtendimento,
        _ when a.ChamadoEm is not null => SituacaoDoAtendimentoClinico.Chamado,
        _ => SituacaoDoAtendimentoClinico.Aguardando,
    };

    private static int Ordem(SituacaoDoAtendimentoClinico s) => s switch
    {
        SituacaoDoAtendimentoClinico.EmAtendimento => 0,
        SituacaoDoAtendimentoClinico.Chamado => 1,
        SituacaoDoAtendimentoClinico.Aguardando => 2,
        _ => 3,
    };

    private static string? Trecho(string? texto)
    {
        if (string.IsNullOrWhiteSpace(texto))
        {
            return null;
        }

        var t = texto.Trim().ReplaceLineEndings(" ");
        return t.Length <= TrechoMaximo ? t : string.Concat(t.AsSpan(0, TrechoMaximo - 1), "…");
    }

    private async Task<Dictionary<Guid, string>> NomesDosConveniosAsync(CancellationToken ct) =>
        (await Dados.ListarAsync(
            from cv in Dados.Ler<ConvenioDeFaturamento>()
            join p in Dados.Ler<Contraparte>() on cv.ContraparteId equals p.Id
            select new { cv.Id, p.Nome }, ct).ConfigureAwait(false)).ToDictionary(x => x.Id, x => x.Nome);
}
