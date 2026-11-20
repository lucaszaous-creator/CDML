using CDML.Aplicacao.Consultorio;
using CDML.Aplicacao.Financeiro.Dados;
using CDML.Aplicacao.Recepcao;
using CDML.Testes.Financeiro.Apoio;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace CDML.Testes.Consultorio;

/// <summary>
/// D022/D032 (dossiê, 19/11): receita, alergia, adendo e documentos de antes da v29 gravaram o nome do USUÁRIO ("Medico"). A
/// leitura mostra o profissional ligado a esse usuário; sem ligação, o nome gravado. O registro não muda.
/// </summary>
public partial class ConsultorioNoBancoTests
{
    [FatoComBanco]
    public async Task O_autor_gravado_com_o_nome_do_usuario_aparece_como_o_profissional_ligado()
    {
        var c = await CenarioAsync();
        await using var a = c.A;
        var medico = await UsuarioAsync(a, "Medico", "medico@clinica.exemplo");
        var turnos = Enumerable.Range(1, 5).Select(d => new TurnoInformado((DayOfWeek)d, new TimeOnly(8, 0), new TimeOnly(17, 0))).ToList();
        await a.Usuario.ComAsync(CDML.Dominio.Acesso.PermissoesDoAcesso.Gerenciar, async () =>
            { (await a.Servico<IServicoDaAgenda>().DefinirGradeAsync(new DadosDaGrade(c.OutroProfissional, 30, turnos, Consulta, medico))).Sucesso.Should().BeTrue(); });

        var autor = await AutorDoRegistroClinico.ResolverAsync(a.Servico<IDadosDoFinanceiro>(), default);
        autor("Medico").Should().Be("Dr. Bruno Exemplo", "o usuário \"Medico\" está ligado ao Dr. Bruno");
        autor("Dra. Ana Exemplo").Should().Be("Dra. Ana Exemplo", "usuário com o mesmo nome do profissional passa igual");
        autor("Recepção Exemplo").Should().Be("Recepção Exemplo", "sem ligação, fica o nome gravado");
        autor(null).Should().BeNull();
    }

    [Fact]
    public void Nome_de_usuario_repetido_em_duas_ligacoes_nao_vira_palpite()
    {
        var mapa = AutorDoRegistroClinico.Mapa([("Medico", "Dr. Um Exemplo"), ("Medico", "Dra. Dois Exemplo"), ("Plantão", "Dr. Três Exemplo")]);
        AutorDoRegistroClinico.Trocar(mapa, "Medico").Should().Be("Medico", "ambíguo: fica o nome gravado");
        AutorDoRegistroClinico.Trocar(mapa, "Plantão").Should().Be("Dr. Três Exemplo");
    }
}
