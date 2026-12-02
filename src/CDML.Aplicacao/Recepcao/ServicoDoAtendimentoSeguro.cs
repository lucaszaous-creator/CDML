using CDML.Aplicacao.Financeiro;
using CDML.Aplicacao.Financeiro.Dados;
using CDML.Aplicacao.Financeiro.Servicos;
using CDML.Aplicacao.Faturamento;
using CDML.Aplicacao.Portas;
using CDML.Dominio.Cadastros;
using CDML.Dominio.Faturamento;
using CDML.Dominio.Financeiro;
using CDML.Dominio.Recepcao;

namespace CDML.Aplicacao.Recepcao;

/// <summary>As regras do convênio na agenda como a tela mostra. <paramref name="Intervalo"/> nulo: vale <paramref name="IntervaloEfetivo"/> (padrão).</summary>
public sealed record RegrasDoConvenioNaTela(Guid ConvenioId, int? Intervalo, int IntervaloEfetivo, IReadOnlyList<Guid> TiposNaoCobertos);

/// <summary>Um atendimento que passou do prazo sem ser finalizado: o aviso ao profissional e à recepção.</summary>
/// <param name="ComChegada">Teve chegada (com a conclusão ligada, conclui sozinho). Sem chegada, é só aviso.</param>
public sealed record AtendimentoSemFinalizar(Guid AgendamentoId, Guid ProfissionalId, string Profissional, Guid PacienteId, string Paciente,
    DateOnly Data, TimeOnly Inicio, bool ComChegada, bool ConclusaoLigada);

/// <summary>A trava de consulta, a cobertura do convênio, a liberação da gerência e a conclusão automática do profissional.</summary>
public interface IServicoDoAtendimentoSeguro
{
    Task<RegrasDoConvenioNaTela> RegrasDoConvenioAsync(Guid convenioId, CancellationToken ct = default);

    /// <summary>Intervalo nulo: padrão seguro; 0: sem trava. Campo: Intervalo.</summary>
    Task<Resultado> DefinirRegrasDoConvenioAsync(Guid convenioId, int? intervaloEmDias, IReadOnlyList<Guid>? tiposNaoCobertos, CancellationToken ct = default);

    /// <summary>A gerência libera a trava para o paciente, o convênio e o dia, com motivo. A cobertura não tem liberação.</summary>
    Task<Resultado<Guid>> LiberarTravaAsync(Guid pacienteId, Guid convenioId, DateOnly data, string? motivo, CancellationToken ct = default);

    Task<Resultado> DefinirConclusaoAutomaticaAsync(Guid profissionalId, bool ligada, int horasDepois, CancellationToken ct = default);

    /// <summary>Os atendimentos dos últimos 7 dias que passaram do prazo sem finalizar (com e sem chegada): o aviso.</summary>
    Task<IReadOnlyList<AtendimentoSemFinalizar>> SemFinalizarAsync(CancellationToken ct = default);

    /// <summary>Conclui sozinho (atendido) só quem tem a conclusão LIGADA e teve CHEGADA. Devolve quantos concluiu.</summary>
    Task<Resultado<int>> ConcluirAutomaticamenteAsync(CancellationToken ct = default);
}

/// <inheritdoc cref="IServicoDoAtendimentoSeguro"/>
public sealed class ServicoDoAtendimentoSeguro(IDadosDoFinanceiro dados, IUsuarioAtual usuario, IRelogio relogio)
    : ServicoDoFinanceiro(dados, usuario, relogio), IServicoDoAtendimentoSeguro
{
    /// <summary>Quem assina a conclusão automática: o sistema, por configuração do profissional (nunca um login fingido).</summary>
    public const string AutorDaConclusao = "Conclusão automática (configuração do profissional)";

    public async Task<RegrasDoConvenioNaTela> RegrasDoConvenioAsync(Guid convenioId, CancellationToken ct = default)
    {
        ExigirLeitura(PermissoesDaRecepcao.Ver);
        var r = await Dados.PrimeiroAsync(Dados.Ler<RegrasDoConvenioNaAgenda>().Where(x => x.Id == convenioId), ct).ConfigureAwait(false);
        return new RegrasDoConvenioNaTela(convenioId, r?.IntervaloEntreConsultasEmDias, RegrasDoConvenioNaAgenda.Efetivo(r?.IntervaloEntreConsultasEmDias), r?.TiposNaoCobertos ?? []);
    }

    public Task<Resultado> DefinirRegrasDoConvenioAsync(Guid convenioId, int? intervaloEmDias, IReadOnlyList<Guid>? tiposNaoCobertos, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoFaturamento.Configurar, async () =>
        {
            await ObterAsync(Dados.Ler<ConvenioDeFaturamento>().Where(c => c.Id == convenioId), "Convênio não encontrado: recarregue a tela.", null, ct).ConfigureAwait(false);
            var r = await Dados.PrimeiroAsync(Dados.Consultar<RegrasDoConvenioNaAgenda>().Where(x => x.Id == convenioId), ct).ConfigureAwait(false);
            if (r is null)
            {
                r = RegrasDoConvenioNaAgenda.Nova(convenioId);
                Dados.Adicionar(r);
            }

            r.Definir(intervaloEmDias, tiposNaoCobertos, Autor, Agora);
            Auditar("convenio.regras-na-agenda", nameof(ConvenioDeFaturamento), convenioId,
                $"Trava de consulta: {(r.IntervaloEfetivo == 0 ? "desligada" : $"{r.IntervaloEfetivo} dias")}; {r.TiposNaoCobertos.Count} tipo(s) fora da cobertura");
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
        }, ct);

    public Task<Resultado<Guid>> LiberarTravaAsync(Guid pacienteId, Guid convenioId, DateOnly data, string? motivo, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDaRecepcao.LiberarTravaDeConsulta, async () =>
        {
            await ObterAsync(Dados.Ler<Contraparte>().Where(c => c.Id == pacienteId), "Paciente não encontrado: recarregue a tela.", null, ct).ConfigureAwait(false);
            var l = LiberacaoDaTravaDeConsulta.Registrar(pacienteId, convenioId, data, motivo, Autor, Agora);
            Dados.Adicionar(l);
            Auditar("convenio.trava-liberada", nameof(Contraparte), pacienteId, $"Trava de consulta liberada para {data:dd/MM/yyyy}", l.Motivo);
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
            return l.Id;
        }, ct);

    public Task<Resultado> DefinirConclusaoAutomaticaAsync(Guid profissionalId, bool ligada, int horasDepois, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDaRecepcao.ConfigurarAgenda, async () =>
        {
            // v91: sem grade; basta o profissional existir.
            await ObterAsync(Dados.Ler<ProfissionalDaClinica>().Where(p => p.Id == profissionalId), "Profissional não encontrado: recarregue a tela.", null, ct).ConfigureAwait(false);
            var c = await Dados.PrimeiroAsync(Dados.Consultar<ConclusaoAutomaticaDoProfissional>().Where(x => x.Id == profissionalId), ct).ConfigureAwait(false);
            if (c is null)
            {
                c = ConclusaoAutomaticaDoProfissional.Nova(profissionalId);
                Dados.Adicionar(c);
            }

            c.Definir(ligada, horasDepois, Autor, Agora);
            Auditar("agenda.conclusao-automatica", nameof(AgendaDoProfissional), profissionalId,
                ligada ? $"Conclusão automática ligada: {horasDepois} h depois do horário, só com chegada" : $"Conclusão automática desligada (aviso em {horasDepois} h)");
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
        }, ct);

    public async Task<IReadOnlyList<AtendimentoSemFinalizar>> SemFinalizarAsync(CancellationToken ct = default)
    {
        ExigirLeitura(PermissoesDaRecepcao.Ver);
        var (lista, _) = await LerAsync(ct).ConfigureAwait(false);
        return lista;
    }

    public Task<Resultado<int>> ConcluirAutomaticamenteAsync(CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDaRecepcao.RegistrarChegada, async () =>
        {
            var (lista, agendamentos) = await LerAsync(ct).ConfigureAwait(false);
            var autor = new Autor(null, AutorDaConclusao);
            var n = 0;
            foreach (var s in lista.Where(s => s.ConclusaoLigada && s.ComChegada))
            {
                var a = agendamentos[s.AgendamentoId];
                a.MarcarAtendido(autor, Agora);
                Auditar("recepcao.atendido", nameof(Agendamento), a.Id, $"Concluído sozinho às {Agora:HH\\:mm}: passou do prazo do profissional, com chegada registrada");
                await RepasseDaTroca.AbaterAsDevolucoesAnterioresAsync(Dados, a, Hoje, autor, Agora, ct).ConfigureAwait(false);
                await RetornoDoAtendimento.GerarSemSalvarAsync(Dados, a, autor, Agora, ct).ConfigureAwait(false);
                n++;
            }

            await Dados.SalvarAsync(ct).ConfigureAwait(false);
            return n;
        }, ct);

    private async Task<(List<AtendimentoSemFinalizar> Lista, Dictionary<Guid, Agendamento> Agendamentos)> LerAsync(CancellationToken ct)
    {
        var agora = Agora;
        var de = Hoje.AddDays(-7);
        var abertos = await Dados.ListarAsync(Dados.Consultar<Agendamento>().Where(a => a.Data >= de && a.Data <= Hoje
            && a.Situacao != SituacaoDoAgendamento.Atendido && a.Situacao != SituacaoDoAgendamento.Cancelado && a.Situacao != SituacaoDoAgendamento.Faltou), ct).ConfigureAwait(false);
        if (abertos.Count == 0)
        {
            return ([], []);
        }

        var configs = (await Dados.ListarAsync(Dados.Ler<ConclusaoAutomaticaDoProfissional>(), ct).ConfigureAwait(false)).ToDictionary(c => c.Id);
        var ids = abertos.Select(a => a.PacienteId).Concat(abertos.Select(a => a.ProfissionalId)).Distinct().ToList();
        var nomes = (await Dados.ListarAsync(Dados.Ler<Contraparte>().Where(c => ids.Contains(c.Id)).Select(c => new { c.Id, c.Nome }), ct).ConfigureAwait(false))
            .ToDictionary(x => x.Id, x => x.Nome);
        var profissionais = (await Dados.ListarAsync(Dados.Ler<ProfissionalDaClinica>().Where(p => ids.Contains(p.Id)).Select(p => new { p.Id, p.Nome }), ct).ConfigureAwait(false))
            .ToDictionary(x => x.Id, x => x.Nome);
        var lista = new List<AtendimentoSemFinalizar>();
        foreach (var a in abertos)
        {
            var c = configs.GetValueOrDefault(a.ProfissionalId);
            if (!ConclusaoAutomaticaDoProfissional.Passou(a, c?.HorasDepois ?? ConclusaoAutomaticaDoProfissional.HorasPadrao, agora))
            {
                continue;
            }

            lista.Add(new AtendimentoSemFinalizar(a.Id, a.ProfissionalId, profissionais.GetValueOrDefault(a.ProfissionalId) ?? "Profissional", a.PacienteId,
                nomes.GetValueOrDefault(a.PacienteId) ?? "Paciente", a.Data, a.Inicio, ConclusaoAutomaticaDoProfissional.TeveChegada(a), c?.Ligada == true));
        }

        return (lista.OrderBy(l => l.Data).ThenBy(l => l.Inicio).ToList(), abertos.ToDictionary(a => a.Id));
    }
}
