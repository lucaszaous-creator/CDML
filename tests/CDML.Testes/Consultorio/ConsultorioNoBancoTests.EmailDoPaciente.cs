using CDML.Aplicacao.Recepcao;
using CDML.Dominio.Cadastros;
using CDML.Dominio.Recepcao;
using CDML.Testes.Financeiro.Apoio;
using FluentAssertions;

namespace CDML.Testes.Consultorio;

/// <summary>D036 (dossiê, 19/11): "teste@" era aceito no novo paciente e virava o usuário do portal. Uma regra só, no domínio.</summary>
public partial class ConsultorioNoBancoTests
{
    private static DadosDoPaciente ComEmail(string nome, string? email) => new(nome, null, new DateOnly(1990, 1, 1), null, SexoDoPaciente.Masculino,
        "(11) 90000-0003", null, email, null, false, false, false, null, null, null, null, null, null);

    [FatoComBanco]
    public async Task Email_sem_dominio_e_recusado_no_novo_paciente_e_na_ficha_junto_do_campo()
    {
        var c = await CenarioAsync();
        await using var a = c.A;
        Recepcao(c);
        var pacientes = a.Servico<IServicoDePacientes>();

        var novo = await pacientes.CadastrarAsync(ComEmail("Zé Exemplo", "teste@"));
        novo.Sucesso.Should().BeFalse();
        novo.Campo.Should().Be("email", "o erro fica junto do campo");
        novo.Mensagem.Should().Contain("E-mail inválido");

        var certo = await pacientes.CadastrarAsync(ComEmail("Zé Exemplo", "ze@exemplo.com.br"));
        certo.Sucesso.Should().BeTrue(certo.Mensagem);
        var ficha = await pacientes.AlterarAsync(certo.Valor, ComEmail("Zé Exemplo", "ze@exemplo"));
        (ficha.Sucesso, ficha.Campo).Should().Be((false, "email"));
    }

    [Theory]
    [InlineData("nome@dominio.com.br", true)]
    [InlineData("a.b+c@clinica.exemplo", true)]
    [InlineData("teste@", false)]
    [InlineData("@dominio.com", false)]
    [InlineData("nome@dominio", false)]
    [InlineData("nome@dominio.c", false)]
    [InlineData("nome@@dominio.com", false)]
    [InlineData("nome @dominio.com", false)]
    [InlineData("nome@.dominio.com", false)]
    public void Formato_do_email_numa_regra_so(string email, bool valido) => Contraparte.EmailValido(email).Should().Be(valido);
}
