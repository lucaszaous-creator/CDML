using CDML.Aplicacao.Acesso;
using CDML.Aplicacao.Recepcao;
using CDML.Dominio.Acesso;
using CDML.Dominio.Faturamento;
using CDML.Dominio.Recepcao;
using CDML.Testes.Financeiro.Apoio;
using CDML.Web.Previa;
using FluentAssertions;

namespace CDML.Testes.Recepcao;

/// <summary>
/// Segurança (auditoria de 19/11/2026): o Master e o Gerente não assinam como profissional de saúde. Antes, quem configurava
/// a agenda ligava um usuário da gestão (ou trocava a ligação do médico) e o consultório passava a reconhecê-lo como o
/// médico, com o nome e o conselho dele na receita e no atestado. Dados fictícios, sem banco.
/// </summary>
public class GestaoNaoAssinaComoProfissionalTests
{
    private static readonly DateTimeOffset Agora = new(2026, 11, 19, 10, 0, 0, TimeSpan.FromHours(-3));

    private sealed record Cenario(ServicoDaAgenda Servico, UsuarioFalso Quem, DadosEmMemoria Dados, ProfissionalDaClinica Medico, Usuario Gerente, Usuario Master, Usuario MedicoA, Usuario MedicoB);

    private static async Task<Cenario> MontarAsync(params string[] permissoes)
    {
        var dados = new DadosEmMemoria();
        var gerente = new Perfil("Gerente", false, PerfilDePartida.Gerente, []);
        var master = new Perfil("Master", true, PerfilDePartida.Nenhum, []);
        var profissional = new Perfil("Profissional", false, PerfilDePartida.Profissional, []);
        var uGerente = new Usuario("Gestora Exemplo", "gestora@clinica.exemplo", gerente.Id, "hash", Agora, Agora);
        var uMaster = new Usuario("Dona Exemplo", "dona@clinica.exemplo", master.Id, "hash", Agora, Agora);
        var uMedicoA = new Usuario("Dra. Ana Exemplo", "ana@clinica.exemplo", profissional.Id, "hash", Agora, Agora);
        var uMedicoB = new Usuario("Dr. Bruno Exemplo", "bruno@clinica.exemplo", profissional.Id, "hash", Agora, Agora);
        var medico = ProfissionalDaClinica.Criar("Dra. Ana Exemplo", "CRM", "000000", "SP", "225125", null, null, Agora);
        foreach (var e in new object[] { gerente, master, profissional, uGerente, uMaster, uMedicoA, uMedicoB, medico })
        {
            dados.Adicionar(e);
        }

        await dados.SalvarAsync();
        var usuario = new UsuarioFalso("Pessoa da Agenda", permissoes);
        return new Cenario(new ServicoDaAgenda(dados, usuario, new RelogioFalso(new DateOnly(2026, 11, 19)), new CalendarioFalso()), usuario,
            dados, medico, uGerente, uMaster, uMedicoA, uMedicoB);
    }

    private static DadosDaGrade Grade(ProfissionalDaClinica p, Guid? usuarioId) =>
        new(p.Id, 30, [new TurnoInformado(DayOfWeek.Monday, new TimeOnly(8, 0), new TimeOnly(12, 0))], null, usuarioId);

    [Fact]
    public async Task Usuario_do_Gerente_ou_do_Master_nao_se_liga_a_um_profissional()
    {
        var c = await MontarAsync(PermissoesDaRecepcao.ConfigurarAgenda, PermissoesDoAcesso.Gerenciar);

        (await c.Servico.DefinirGradeAsync(Grade(c.Medico, c.Gerente.Id))).Mensagem.Should().Be(GestaoNaoAssina.Frase);
        (await c.Servico.DefinirGradeAsync(Grade(c.Medico, c.Master.Id))).Mensagem.Should().Be(GestaoNaoAssina.Frase);
        c.Dados.Ler<AgendaDoProfissional>().Should().BeEmpty("nada foi gravado");
    }

    [Fact]
    public async Task Sem_ser_Master_nem_a_primeira_ligacao_passa_e_salvar_a_grade_sem_mudar_a_ligacao_continua()
    {
        var c = await MontarAsync(PermissoesDaRecepcao.ConfigurarAgenda);

        var primeira = await c.Servico.DefinirGradeAsync(Grade(c.Medico, c.MedicoA.Id));
        primeira.Sucesso.Should().BeFalse("ligar a primeira vez também é do Master (decisão do dono, 19/11)");
        primeira.Mensagem.Should().Be(GestaoNaoAssina.FraseDaTroca);
        c.Dados.Ler<AgendaDoProfissional>().Should().BeEmpty();

        (await c.Servico.DefinirGradeAsync(Grade(c.Medico, null))).Sucesso.Should().BeTrue("a grade sem usuário continua com a agenda");
    }

    [Fact]
    public async Task Com_o_profissional_ligado_pelo_Master_a_agenda_salva_a_grade_mas_nao_troca_nem_desliga()
    {
        var c = await MontarAsync(PermissoesDaRecepcao.ConfigurarAgenda);
        await c.Quem.ComAsync(PermissoesDoAcesso.Gerenciar, async () =>
            { (await c.Servico.DefinirGradeAsync(Grade(c.Medico, c.MedicoA.Id))).Sucesso.Should().BeTrue(); });

        (await c.Servico.DefinirGradeAsync(Grade(c.Medico, c.MedicoA.Id))).Sucesso.Should().BeTrue("salvar a grade com o mesmo usuário continua");
        (await c.Servico.DefinirGradeAsync(Grade(c.Medico, c.MedicoB.Id))).Mensagem.Should().Be(GestaoNaoAssina.FraseDaTroca);
        (await c.Servico.DefinirGradeAsync(Grade(c.Medico, null))).Mensagem.Should().Be(GestaoNaoAssina.FraseDaTroca);
        c.Dados.Ler<AgendaDoProfissional>().Single().UsuarioId.Should().Be(c.MedicoA.Id, "a ligação do médico não muda");
    }

    [Fact]
    public async Task O_Master_troca_a_ligacao_e_a_troca_fica_na_trilha()
    {
        var c = await MontarAsync(PermissoesDaRecepcao.ConfigurarAgenda, PermissoesDoAcesso.Gerenciar);

        (await c.Servico.DefinirGradeAsync(Grade(c.Medico, c.MedicoA.Id))).Sucesso.Should().BeTrue();
        (await c.Servico.DefinirGradeAsync(Grade(c.Medico, c.MedicoB.Id))).Sucesso.Should().BeTrue();
        c.Dados.Ler<AgendaDoProfissional>().Single().UsuarioId.Should().Be(c.MedicoB.Id);
        c.Dados.Ler<CDML.Dominio.Financeiro.RegistroDeAuditoria>().Select(a => a.Resumo).Should().Contain(r => r.Contains($"{c.MedicoA.Id} → {c.MedicoB.Id}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task D042_o_usuario_promovido_a_Master_deixa_de_ser_o_profissional_nas_linhas_do_consultorio()
    {
        // Ligação antiga gravada: o usuário do médico foi promovido a Master. Antes, o Meu dia o tratava como o médico (linhas
        // "dele", Chamar e Atender ativos) e o serviço recusava calado; agora as linhas não são dele e a tela diz o motivo.
        var c = await MontarAsync(PermissoesDaRecepcao.ConfigurarAgenda, PermissoesDoAcesso.Gerenciar);
        (await c.Servico.DefinirGradeAsync(Grade(c.Medico, c.MedicoA.Id))).Sucesso.Should().BeTrue();
        var logado = new UsuarioFalso("Dra. Ana Exemplo", []);
        logado.Entrar("Dra. Ana Exemplo", [], c.MedicoA.Id);
        (await CDML.Aplicacao.Consultorio.ProfissionalEmVista.DoUsuarioAsync(c.Dados, logado, default))?.Id.Should().Be(c.Medico.Id, "o médico ligado é o profissional");

        c.MedicoA.DefinirAcessos(c.Master.PerfilId, [], []);
        await c.Dados.SalvarAsync();
        (await CDML.Aplicacao.Consultorio.ProfissionalEmVista.DoUsuarioAsync(c.Dados, logado, default)).Should().BeNull("Master e Gerente não são o profissional (GestaoNaoAssina)");
    }
}
