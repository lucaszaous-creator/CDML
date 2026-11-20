using CDML.Aplicacao.Consultorio;
using CDML.Aplicacao.Faturamento;
using CDML.Aplicacao.Financeiro.Dados;
using CDML.Aplicacao.Recepcao;
using CDML.Dominio.Consultorio;
using CDML.Dominio.Financeiro;
using CDML.Testes.Financeiro.Apoio;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace CDML.Testes.Consultorio;

/// <summary>
/// A triagem no PostgreSQL (dados fictícios): a enfermagem tria quem chegou, assinando com o COREN; a classificação mínima
/// vem dos sinais; a fila do médico ordena pela classificação; depois do atendimento começar, a triagem não muda.
/// </summary>
public partial class ConsultorioNoBancoTests
{
    private static readonly string[] DaEnfermagem = [PermissoesDaTriagem.Triar];

    private static ServicoDaTriagem Triagem(AmbienteComBanco a) => new(a.Servico<IDadosDoFinanceiro>(), a.Usuario, a.Relogio);

    /// <summary>Uma enfermeira fictícia, com COREN, ligada ao usuário pela agenda (assim a triagem é assinada).</summary>
    private static async Task<Guid> EnfermeiraAsync(Cenario c, string? numeroDoCoren = "654321")
    {
        var a = c.A;
        a.Usuario.Entrar("Renata Gestora", [.. UsuarioFalso.TodasAsPermissoes]);
        var enf = (await a.Servico<IServicoDeCadastrosDoFaturamento>().CriarProfissionalAsync(
            new DadosDoProfissional("Enf. Carla Exemplo", "COREN", numeroDoCoren ?? "1", "SP", "223505", null))).Valor;
        var usuario = await UsuarioAsync(a, "Enf. Carla Exemplo", "enf.carla@clinica.exemplo");
        a.Usuario.Entrar("Joana Recepção", DaRecepcao, Guid.NewGuid());
        var turnos = Enumerable.Range(1, 5).Select(d => new TurnoInformado((DayOfWeek)d, new TimeOnly(8, 0), new TimeOnly(17, 0))).ToList();
        await a.Usuario.ComAsync(CDML.Dominio.Acesso.PermissoesDoAcesso.Gerenciar, async () => { (await a.Servico<IServicoDaAgenda>().DefinirGradeAsync(new DadosDaGrade(enf, 30, turnos, null, usuario))).Sucesso.Should().BeTrue(); }); // ligar é do Master (dono, 19/11)
        return usuario;
    }

    private static TriagemInformada Febre(ClassificacaoDeRisco c, string? justificativa = null) =>
        new("Febre e dor de garganta há 2 dias", c, PressaoSistolica: 120, PressaoDiastolica: 80, FrequenciaCardiaca: 98, Temperatura: 39.2m, Saturacao: 97, Dor: 4,
            JustificativaAbaixoDoSugerido: justificativa);

    [FatoComBanco]
    public async Task C20_os_sinais_da_triagem_entram_nos_sinais_no_tempo_do_paciente()
    {
        // Bot Consultório (19/11): com 70 kg e 168 cm na triagem, o atendimento mostrava "Peso 0 · IMC 0 · Pressão 0".
        var c = await CenarioAsync();
        await using var a = c.A;
        var enfermeira = await EnfermeiraAsync(c);
        var ag = await ChegouAsync(c, 14);
        a.Usuario.Entrar("Enf. Carla Exemplo", DaEnfermagem, enfermeira);
        (await Triagem(a).TriarAsync(ag, new TriagemInformada("Controle de rotina", ClassificacaoDeRisco.NaoUrgente, PressaoSistolica: 120, PressaoDiastolica: 80,
            Peso: 70m, Altura: 168, Glicemia: 95))).Sucesso.Should().BeTrue();

        Dra(c);
        var s = (await new ServicoDoAtendimentoV8(a.Servico<IDadosDoFinanceiro>(), a.Usuario, a.Relogio).SinaisNoTempoAsync(c.Paciente))!;
        s.Peso.Select(p => p.Valor).Should().Equal(70m);
        s.Imc.Should().ContainSingle().Which.Valor.Should().BeApproximately(24.8m, 0.1m);
        s.Pressao.Select(p => (p.Valor, p.Valor2)).Should().Equal((120m, (decimal?)80m));
        s.Glicemia.Should().ContainSingle().Which.Should().Match<PontoDeSinal>(p => p.Valor == 95m && p.Nota == "na triagem");
    }

    [FatoComBanco]
    public async Task Enfermagem_tria_com_o_coren_a_classificacao_minima_vem_dos_sinais_e_o_medico_ve_a_fila_por_risco()
    {
        var c = await CenarioAsync();
        await using var a = c.A;
        var enfermeira = await EnfermeiraAsync(c);
        var leve = await ChegouAsync(c, 14);
        var grave = await ChegouAsync(c, 15);

        a.Usuario.Entrar("Enf. Carla Exemplo", DaEnfermagem, enfermeira);
        var fila = await Triagem(a).FilaAsync();
        (fila.AguardandoTriagem, fila.Triados).Should().Be((2, 0));

        // 39,2 °C pede pelo menos "Urgente": mais leve, só com justificativa.
        Triagem(a).Sugerir(Febre(ClassificacaoDeRisco.NaoUrgente)).Should().Be(ClassificacaoDeRisco.Urgente);
        var semMotivo = await Triagem(a).TriarAsync(leve, Febre(ClassificacaoDeRisco.NaoUrgente));
        (semMotivo.Sucesso, semMotivo.Campo).Should().Be((false, "justificativa"));
        var comMotivo = await Triagem(a).TriarAsync(leve, Febre(ClassificacaoDeRisco.PoucoUrgente, "Tomou antitérmico há 30 min; reavaliar na sala"));
        comMotivo.Sucesso.Should().BeTrue(comMotivo.Mensagem);
        (comMotivo.Valor!.RegistroNoConselho, comMotivo.Valor.RegistradaPor, comMotivo.Valor.Sugerida).Should().Be(("COREN-SP 654321", "Enf. Carla Exemplo", ClassificacaoDeRisco.Urgente));

        var emergencia = await Triagem(a).TriarAsync(grave, new TriagemInformada("Falta de ar", ClassificacaoDeRisco.Emergencia, Saturacao: 86, FrequenciaRespiratoria: 32));
        emergencia.Sucesso.Should().BeTrue(emergencia.Mensagem);
        (await a.Banco().Set<RegistroDeAuditoria>().Where(r => r.Acao.StartsWith("triagem.")).Select(r => r.Resumo).ToListAsync())
            .Should().HaveCount(2).And.NotContain(r => r.Contains("garganta") || r.Contains("ar"), "a trilha diz a classificação, nunca a queixa");

        fila = await Triagem(a).FilaAsync();
        fila.Linhas.Select(l => l.Classificacao).Should().Equal(ClassificacaoDeRisco.Emergencia, ClassificacaoDeRisco.PoucoUrgente);
        fila.Emergencias.Should().Be(1);

        // O médico vê a fila pela classificação (a emergência na frente, mesmo tendo chegado depois) e lê a triagem.
        Dra(c);
        var doMedico = await Leituras(a).FilaAsync();
        doMedico.Linhas.Select(l => l.AgendamentoId).Should().Equal(grave, leve);
        doMedico.Linhas[0].Classificacao.Should().Be(ClassificacaoDeRisco.Emergencia);
        (await Triagem(a).TriagemAsync(grave))!.Saturacao.Should().Be(86);

        // Começou o atendimento: a triagem não muda mais (vira prontuário).
        (await Atos(a).IniciarAsync(grave)).Sucesso.Should().BeTrue();
        a.Usuario.Entrar("Enf. Carla Exemplo", DaEnfermagem, enfermeira);
        (await Triagem(a).TriarAsync(grave, new TriagemInformada("Outra", ClassificacaoDeRisco.Urgente, Saturacao: 95))).Mensagem.Should().Contain("O atendimento já começou");
        (await Triagem(a).TriagemAsync(grave))!.PodeRefazer.Should().BeFalse();

        // Refazer antes do atendimento vale e conta a versão.
        var refeita = await Triagem(a).TriarAsync(leve, Febre(ClassificacaoDeRisco.Urgente));
        (refeita.Valor!.Versao, refeita.Valor.JustificativaAbaixoDoSugerido).Should().Be((2, (string?)null));
        (await a.Banco().Set<TriagemDoAtendimento>().CountAsync()).Should().Be(2, "uma triagem por agendamento");
    }

    [FatoComBanco]
    public async Task Sem_coren_ou_sem_ligacao_nao_tria_e_a_recepcao_nao_le_a_triagem()
    {
        var c = await CenarioAsync();
        await using var a = c.A;
        var ag = await ChegouAsync(c, 14);

        a.Usuario.Entrar("Alguém sem ligação", DaEnfermagem, Guid.NewGuid());
        (await Triagem(a).TriarAsync(ag, Febre(ClassificacaoDeRisco.Urgente))).Mensagem.Should().Be(BaseDoConsultorio.FraseSemProfissional);

        // D051: com valores impossíveis, as faixas vêm primeiro, todas de uma vez e cada uma no seu campo (antes, só o vínculo).
        var impossivel = await Triagem(a).TriarAsync(ag, new TriagemInformada("Dor", ClassificacaoDeRisco.Urgente, PressaoSistolica: 999, PressaoDiastolica: 10,
            Temperatura: 60m, Saturacao: 150, Dor: -4, FrequenciaCardiaca: 80));
        impossivel.Sucesso.Should().BeFalse();
        impossivel.Erros.Select(e => e.Campo).Should().BeEquivalentTo(["pressaoSistolica", "pressaoDiastolica", "temperatura", "saturacao", "dor"]);
        impossivel.Erros.Single(e => e.Campo == "temperatura").Frase.Should().Contain("entre 30 e 45");

        var enfermeira = await EnfermeiraAsync(c);
        a.Usuario.Entrar("Enf. Carla Exemplo", DaEnfermagem, enfermeira);
        (await Triagem(a).TriarAsync(ag, Febre(ClassificacaoDeRisco.Urgente))).Sucesso.Should().BeTrue();

        Recepcao(c);
        (await Triagem(a).TriagemAsync(ag)).Should().BeNull("a triagem é prontuário: a recepção não lê");
        var semFila = () => Triagem(a).FilaAsync();
        await semFila.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Theory]
    [InlineData(null, null, null, null, null, ClassificacaoDeRisco.NaoUrgente)]
    [InlineData(37.9, null, null, null, null, ClassificacaoDeRisco.PoucoUrgente)]
    [InlineData(null, 93, null, null, null, ClassificacaoDeRisco.Urgente)]
    [InlineData(null, 88, null, null, null, ClassificacaoDeRisco.Emergencia)]
    [InlineData(null, null, 185, null, null, ClassificacaoDeRisco.Urgente)]
    [InlineData(null, null, null, 9, null, ClassificacaoDeRisco.Urgente)]
    [InlineData(null, null, null, null, 45, ClassificacaoDeRisco.Emergencia)]
    public void Classificacao_minima_pelos_sinais(double? temperatura, int? saturacao, int? sistolica, int? dor, int? glicemia, ClassificacaoDeRisco esperada) =>
        RegrasDaTriagem.Sugerir(new TriagemInformada("Queixa", ClassificacaoDeRisco.NaoUrgente, PressaoSistolica: sistolica, Temperatura: (decimal?)temperatura,
            Saturacao: saturacao, Glicemia: glicemia, Dor: dor)).Should().Be(esperada);
}
