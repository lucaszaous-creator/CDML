using CDML.Web.Design;
using CDML.Web.Telas.Recepcao;
using FluentAssertions;

namespace CDML.Testes.Telas;

/// <summary>D039 (dossiê, 20/11): a Recepção do dia nunca abre numa etapa vazia quando há gente no dia.</summary>
public class AbaInicialDaRecepcaoTests
{
    private static List<Aba> Abas(int aChegar, int naClinica, int aReceber, int atendidos, int faltas) =>
    [
        new("a-chegar", "A chegar", aChegar), new("na-clinica", "Na clínica", naClinica), new("a-receber", "A receber", aReceber),
        new("atendidos", "Atendidos", atendidos), new("faltas", "Faltas", faltas),
        new("todos", "Todos", aChegar + naClinica + atendidos + faltas), new("linha", "Linha do tempo", 3), new("retornos", "Retornos"),
    ];

    [Fact]
    public void Com_gente_a_chegar_abre_em_A_chegar() => RecepcaoDoDia.AbaInicial(Abas(4, 2, 1, 3, 0)).Should().Be("a-chegar");

    [Fact]
    public void As_22h_com_todos_atendidos_abre_em_Atendidos() => RecepcaoDoDia.AbaInicial(Abas(0, 0, 0, 7, 1)).Should().Be("atendidos");

    [Fact]
    public void Sem_ninguem_a_chegar_abre_onde_ha_gente_na_ordem_do_dia() => RecepcaoDoDia.AbaInicial(Abas(0, 3, 2, 1, 0)).Should().Be("na-clinica");

    [Fact]
    public void Dia_vazio_fica_em_A_chegar_com_o_estado_vazio_de_sempre() => RecepcaoDoDia.AbaInicial(Abas(0, 0, 0, 0, 0)).Should().Be("a-chegar");
}
