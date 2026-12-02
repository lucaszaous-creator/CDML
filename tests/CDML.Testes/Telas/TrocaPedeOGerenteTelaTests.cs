using Bunit;
using CDML.Aplicacao.Recepcao;
using CDML.Dominio.Recepcao;
using CDML.Web.Contratos;
using CDML.Web.Ligacoes;
using CDML.Web.Telas.Recepcao;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;

namespace CDML.Testes.Telas;

/// <summary>
/// v101 (Chefe, 02/12/2026): trocar por um mais barato depois de atendido ou pago, sem a permissão de ajustar o valor, a prévia
/// explica, "Trocar atendimento" fica desabilitado e a tela oferece "Pedir ao gerente". O repasse já fechado aparece como aviso.
/// </summary>
public class TrocaPedeOGerenteTelaTests : ContextoDasTelas
{
    private readonly TrocaFalsa _troca = new();

    public TrocaPedeOGerenteTelaTests() => Services.AddSingleton<ITrocaDeAtendimentoNaTela>(_troca);

    public sealed class TrocaFalsa : ITrocaDeAtendimentoNaTela
    {
        public static readonly Guid Barato = Guid.NewGuid();
        public static readonly Guid Caro = Guid.NewGuid();
        public string? PedeOGerente { get; set; } = "Trocar por um atendimento mais barato depois de pago é como dar desconto: só quem ajusta o valor do atendimento (a gerência) faz. Peça ao gerente.";
        public int Pedidos { get; private set; }
        public int Trocas { get; private set; }

        public Task<TrocaNaTela?> PrepararAsync(Guid agendamentoId, CancellationToken ct = default) => Task.FromResult<TrocaNaTela?>(new TrocaNaTela(agendamentoId,
            "Paciente Fictícia", "Dra. Fictícia", new DateOnly(2026, 11, 12), new TimeOnly(9, 0), false, Caro, "Consulta com preventivo", false, 250m, 250m, null, null,
            [new OpcaoDeTroca(Barato, "Consulta sem preventivo", TipoDeAgendamento.Consulta, 30, 180m)]));

        public Task<TrocaNaResposta> PreverTrocaAsync(Guid agendamentoId, Guid? tipoId, CancellationToken ct = default) =>
            Task.FromResult(new TrocaNaResposta(new ResultadoDaAcao(true, "Prévia pronta.", new Dictionary<string, string>()), new PreviaDaTroca("Consulta com preventivo",
                "Consulta sem preventivo", 250m, 180m, 250m, 0m, 70m, false, null, null,
                "O repasse de Dra. Fictícia deste atendimento já foi fechado: a diferença (−R$ 20,00) entra como ajuste no repasse de 12/2026.", PedeOGerente)));

        public Task<TrocaNaResposta> TrocarAsync(Guid agendamentoId, Guid? tipoId, CancellationToken ct = default)
        {
            Trocas++;
            return PreverTrocaAsync(agendamentoId, tipoId, ct);
        }

        public Task<TrocaNaResposta> PreverAjusteAsync(Guid agendamentoId, decimal? valor, CancellationToken ct = default) => throw new InvalidOperationException("Não usado.");

        public Task<TrocaNaResposta> AjustarValorAsync(Guid agendamentoId, decimal? valor, MotivoDoAjusteDeValor? motivo, string? detalhe, CancellationToken ct = default) =>
            throw new InvalidOperationException("Não usado.");

        public Task<ResultadoDaAcao> PedirAoGerenteAsync(Guid agendamentoId, Guid? tipoId, CancellationToken ct = default)
        {
            Pedidos++;
            return Task.FromResult(new ResultadoDaAcao(true, "Pedido enviado à gerência: o recado está em Recados.", new Dictionary<string, string>()));
        }
    }

    private IRenderedComponent<TrocaDoAtendimento> Prevista()
    {
        var t = RenderComponent<TrocaDoAtendimento>(p => p.Add(x => x.AgendamentoId, Guid.NewGuid()));
        Esperar(t, () => t.FindAll("#tr-tipo").Count == 1);
        EscolherNoChip(t, "tr-tipo", "Consulta sem preventivo");
        Esperar(t, () => t.FindAll("[data-previa-da-troca]").Count == 1);
        return t;
    }

    [Fact]
    public void Sem_a_permissao_explica_desabilita_a_troca_e_pede_ao_gerente()
    {
        var t = Prevista();
        t.Find("[data-pede-o-gerente]").TextContent.Should().Contain("Peça ao gerente");
        t.Find("[data-aviso-do-repasse]").TextContent.Should().Contain("entra como ajuste no repasse de 12/2026");
        t.Find("[data-acao=confirmar-troca]").HasAttribute("disabled").Should().BeTrue("a troca fica desabilitada");
        NaFila(t, () => t.Find("[data-acao=confirmar-troca]").Click());
        _troca.Trocas.Should().Be(0);

        NaFila(t, () => t.Find("[data-acao=pedir-ao-gerente]").Click());
        Esperar(t, () => _troca.Pedidos == 1);
        Esperar(t, () => t.Find("[data-acao=pedir-ao-gerente]").HasAttribute("disabled"));
        t.Find("[data-acao=pedir-ao-gerente]").TextContent.Should().Contain("Pedido enviado", "não pede duas vezes");
    }

    [Fact]
    public void Com_a_permissao_nao_ha_pedido_e_a_troca_fica_ativa()
    {
        _troca.PedeOGerente = null;
        var t = Prevista();
        t.FindAll("[data-pede-o-gerente], [data-acao=pedir-ao-gerente]").Should().BeEmpty();
        t.Find("[data-acao=confirmar-troca]").HasAttribute("disabled").Should().BeFalse();
    }
}
