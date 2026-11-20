using CDML.Aplicacao.Financeiro;
using CDML.Aplicacao.Financeiro.Dados;
using CDML.Aplicacao.Financeiro.Servicos;
using CDML.Aplicacao.Portas;
using CDML.Aplicacao.Recepcao;
using CDML.Dominio.Acesso;
using CDML.Dominio.Cadastros;
using CDML.Dominio.Consultorio;
using CDML.Dominio.Faturamento;
using CDML.Dominio.Recepcao;

namespace CDML.Aplicacao.Consultorio;

/// <summary>
/// As permissões da triagem. Triar pede a permissão E um usuário ligado a um profissional com o registro no conselho (COREN):
/// a triagem é assinada. O Profissional (médico) também tria, quando a clínica não tem enfermagem.
/// </summary>
public static class PermissoesDaTriagem
{
    [Permissao("Triagem", "triar", PerfisDePartida = PerfilDePartida.Enfermagem | PerfilDePartida.Profissional,
        Descricao = "Ver a fila da triagem de hoje e registrar a triagem (sinais vitais, dor, glicemia, queixa e classificação de risco), assinada com o registro no conselho.")]
    public const string Triar = "Triagem.Triar";
}

/// <summary>Uma linha da fila da triagem: quem chegou hoje e ainda não entrou no consultório.</summary>
/// <param name="Classificacao">Nula: ainda não triado.</param>
public sealed record LinhaDaTriagem(
    Guid AgendamentoId,
    Guid PacienteId,
    string Paciente,
    int? Idade,
    string Profissional,
    TimeOnly Horario,
    DateTimeOffset ChegouEm,
    int EsperaEmMinutos,
    int NivelDePrioridade,
    IReadOnlyList<string> Prioridades,
    ClassificacaoDeRisco? Classificacao,
    DateTimeOffset? TriadoEm,
    decimal? UltimoPeso = null,
    int? UltimaAltura = null,
    DateTimeOffset? UltimaAfericaoEm = null,
    IReadOnlyList<string>? Alergias = null);

/// <summary>A fila da triagem: os não triados primeiro (prioridade legal, chegada), depois os triados pela classificação.</summary>
public sealed record FilaDaTriagem(DateOnly Hoje, IReadOnlyList<LinhaDaTriagem> Linhas)
{
    public int AguardandoTriagem => Linhas.Count(l => l.Classificacao is null);

    public int Triados => Linhas.Count(l => l.Classificacao is not null);

    public int Emergencias => Linhas.Count(l => l.Classificacao == ClassificacaoDeRisco.Emergencia);
}

/// <summary>A triagem como a enfermagem e o médico veem.</summary>
public sealed record TriagemNaTela(
    Guid Id,
    Guid AgendamentoId,
    string Queixa,
    int? PressaoSistolica,
    int? PressaoDiastolica,
    int? FrequenciaCardiaca,
    int? FrequenciaRespiratoria,
    decimal? Temperatura,
    int? Saturacao,
    decimal? Peso,
    int? Altura,
    int? Glicemia,
    int? Dor,
    ClassificacaoDeRisco Classificacao,
    ClassificacaoDeRisco Sugerida,
    string? JustificativaAbaixoDoSugerido,
    string? Observacao,
    string RegistradaPor,
    string RegistroNoConselho,
    DateTimeOffset RegistradaEm,
    int Versao,
    bool PodeRefazer);

public interface IServicoDaTriagem
{
    /// <summary>Registra (ou refaz, antes de o atendimento começar) a triagem do agendamento. Devolve a classificação sugerida pelos sinais.</summary>
    Task<Resultado<TriagemNaTela>> TriarAsync(Guid agendamentoId, TriagemInformada triagem, CancellationToken ct = default);

    Task<FilaDaTriagem> FilaAsync(CancellationToken ct = default);

    /// <summary>A triagem do agendamento; nula se não houve, ou se a pessoa não tria nem lê o prontuário.</summary>
    Task<TriagemNaTela?> TriagemAsync(Guid agendamentoId, CancellationToken ct = default);

    /// <summary>A classificação que os sinais pedem, para a tela mostrar enquanto a enfermagem digita (não grava nada).</summary>
    ClassificacaoDeRisco Sugerir(TriagemInformada triagem);
}

/// <inheritdoc cref="IServicoDaTriagem"/>
public sealed class ServicoDaTriagem(IDadosDoFinanceiro dados, IUsuarioAtual usuario, IRelogio relogio)
    : BaseDoConsultorio(dados, usuario, relogio), IServicoDaTriagem
{
    public ClassificacaoDeRisco Sugerir(TriagemInformada triagem) => RegrasDaTriagem.Sugerir(triagem);

    public Task<Resultado<TriagemNaTela>> TriarAsync(Guid agendamentoId, TriagemInformada triagem, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDaTriagem.Triar, async () =>
        {
            ArgumentNullException.ThrowIfNull(triagem);

            // D051: as faixas fisiológicas primeiro (cada campo com a sua frase, de uma vez), antes do vínculo do usuário: quem
            // digitou PA 999 ou 60 °C vê o campo marcado, e não só a frase de quem não assina.
            RegrasDaTriagem.ConferirSinaisDaTriagem(triagem);
            var eu = await ExigirProfissionalAsync(ct).ConfigureAwait(false);
            var prof = await ObterAsync(Dados.Ler<ProfissionalDaClinica>().Where(p => p.Id == eu.Id), "Cadastro de profissional não encontrado.", null, ct).ConfigureAwait(false);
            var registro = RegrasDaTriagem.Registro(prof.Conselho, prof.NumeroNoConselho, prof.UfDoConselho);
            var a = await ObterAsync(Dados.Ler<Agendamento>().Where(x => x.Id == agendamentoId), "Agendamento não encontrado: recarregue a tela.", null, ct).ConfigureAwait(false);
            var t = await Dados.PrimeiroAsync(Dados.Consultar<TriagemDoAtendimento>().Where(x => x.AgendamentoId == agendamentoId), ct).ConfigureAwait(false);
            if (t is null)
            {
                t = TriagemDoAtendimento.Registrar(a, triagem, registro, Hoje, Autor, Agora);
                Dados.Adicionar(t);
            }
            else
            {
                t.Refazer(a, triagem, registro, Hoje, Autor, Agora);
            }

            // A trilha diz o que foi feito e a classificação (que a recepção e a gestão precisam para a fila), nunca os sinais nem a queixa.
            Auditar(t.Registros == 1 ? "triagem.registrada" : "triagem.refeita", nameof(Agendamento), a.Id,
                $"Triagem {(t.Registros == 1 ? "registrada" : $"refeita ({t.Registros}ª versão)")}: {RegrasDaTriagem.Rotulo(t.Classificacao)}"
                + (t.JustificativaAbaixoDoSugerido is null ? string.Empty : $" (abaixo do sugerido: {RegrasDaTriagem.Rotulo(t.Sugerida)})"),
                t.JustificativaAbaixoDoSugerido);
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
            return NaTela(t, true);
        }, ct);

    public async Task<FilaDaTriagem> FilaAsync(CancellationToken ct = default)
    {
        ExigirLeitura(PermissoesDaTriagem.Triar);
        var hoje = Hoje;
        var linhas = await Dados.ListarAsync(
            from a in Dados.Ler<Agendamento>().Where(a => a.Data == hoje && a.Situacao == SituacaoDoAgendamento.Chegou && a.ChegouEm != null)
            join c in Dados.Ler<Contraparte>() on a.PacienteId equals c.Id
            join f in Dados.Ler<Paciente>() on a.PacienteId equals f.Id into fichas
            from f in fichas.DefaultIfEmpty()
            join p in Dados.Ler<ProfissionalDaClinica>() on a.ProfissionalId equals p.Id
            join t in Dados.Ler<TriagemDoAtendimento>() on a.Id equals t.AgendamentoId into ts
            from t in ts.DefaultIfEmpty()
            select new
            {
                A = a, c.Nome, NomeSocial = f == null ? null : f.NomeSocial, Nascimento = f == null ? null : f.DataDeNascimento, Profissional = p.Nome,
                Classificacao = t == null ? (ClassificacaoDeRisco?)null : t.Classificacao, TriadoEm = t == null ? (DateTimeOffset?)null : t.RegistradaEm,
            }, ct).ConfigureAwait(false);
        // A última aferição do paciente (peso e altura de uma triagem anterior) e as alergias ativas vêm junto: a enfermagem confere,
        // não digita de novo (o sistema preenche o que sabe), e vê a alergia antes de qualquer medicação.
        var pacientes = linhas.Select(l => l.A.PacienteId).Distinct().ToList();
        var anteriores = (await Dados.ListarAsync(Dados.Ler<TriagemDoAtendimento>()
                .Where(t => pacientes.Contains(t.PacienteId) && (t.Peso != null || t.Altura != null))
                .Select(t => new Afericao(t.PacienteId, t.AgendamentoId, t.Peso, t.Altura, t.RegistradaEm)), ct).ConfigureAwait(false))
            .GroupBy(t => t.PacienteId).ToDictionary(g => g.Key, g => g.OrderByDescending(t => t.RegistradaEm).ToList());
        var alergias = (await Dados.ListarAsync(Dados.Ler<ProblemaDoPaciente>()
                .Where(x => pacientes.Contains(x.PacienteId) && x.Tipo == TipoDeProblema.Alergia && x.Situacao == SituacaoDoProblema.Ativo)
                .Select(x => new { x.PacienteId, x.Descricao }), ct).ConfigureAwait(false))
            .ToLookup(x => x.PacienteId, x => x.Descricao);
        var agora = Agora;
        var resultado = linhas.Select(l => new LinhaDaTriagem(l.A.Id, l.A.PacienteId, Paciente.NomeParaChamar(l.Nome, l.NomeSocial),
                l.Nascimento is { } n ? Paciente.Idade(n, hoje) : null, l.Profissional, l.A.Inicio, l.A.ChegouEm!.Value,
                Math.Max(0, (int)(agora - l.A.ChegouEm.Value).TotalMinutes), (int)RegrasDaFila.Nivel(l.Nascimento, l.A.Prioridade, hoje),
                RegrasDaFila.Motivos(l.Nascimento, l.A.Prioridade, hoje), l.Classificacao, l.TriadoEm,
                Ultima(anteriores, l.A.PacienteId, l.A.Id)?.Peso, Ultima(anteriores, l.A.PacienteId, l.A.Id)?.Altura,
                Ultima(anteriores, l.A.PacienteId, l.A.Id)?.RegistradaEm, alergias[l.A.PacienteId].ToList()))
            .OrderBy(l => l.Classificacao is null ? 0 : 1)
            .ThenBy(l => l.Classificacao ?? ClassificacaoDeRisco.NaoUrgente)
            .ThenByDescending(l => l.NivelDePrioridade)
            .ThenBy(l => l.ChegouEm)
            .ToList();
        return new FilaDaTriagem(hoje, resultado);
    }

    public async Task<TriagemNaTela?> TriagemAsync(Guid agendamentoId, CancellationToken ct = default)
    {
        var tria = Usuario.Pode(PermissoesDaTriagem.Triar) && await ProfissionalDoUsuarioAsync(ct).ConfigureAwait(false) is not null;
        if (!tria && !await LeProntuarioInternoAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        var t = await Dados.PrimeiroAsync(Dados.Ler<TriagemDoAtendimento>().Where(x => x.AgendamentoId == agendamentoId), ct).ConfigureAwait(false);
        if (t is null)
        {
            return null;
        }

        RegistrarLeitura(t.PacienteId, OndeFoiLido.Triagem, t.Id, "Triagem");
        await Dados.SalvarAsync(ct).ConfigureAwait(false);
        var situacao = await Dados.PrimeiroAsync(Dados.Ler<Agendamento>().Where(x => x.Id == agendamentoId).Select(x => x.Situacao), ct).ConfigureAwait(false);
        return NaTela(t, tria && situacao == SituacaoDoAgendamento.Chegou);
    }

    /// <summary>A aferição mais recente do paciente que não seja a deste agendamento.</summary>
    private static Afericao? Ultima(Dictionary<Guid, List<Afericao>> anteriores, Guid paciente, Guid agendamento) =>
        anteriores.TryGetValue(paciente, out var lista) ? lista.FirstOrDefault(x => x.AgendamentoId != agendamento) : null;

    private sealed record Afericao(Guid PacienteId, Guid AgendamentoId, decimal? Peso, int? Altura, DateTimeOffset RegistradaEm);

    internal static TriagemNaTela NaTela(TriagemDoAtendimento t, bool podeRefazer) =>
        new(t.Id, t.AgendamentoId, t.Queixa, t.PressaoSistolica, t.PressaoDiastolica, t.FrequenciaCardiaca, t.FrequenciaRespiratoria, t.Temperatura, t.Saturacao,
            t.Peso, t.Altura, t.Glicemia, t.Dor, t.Classificacao, t.Sugerida, t.JustificativaAbaixoDoSugerido, t.Observacao, t.RegistradaPorNome,
            t.RegistroNoConselho, t.RegistradaEm, t.Registros, podeRefazer);
}
