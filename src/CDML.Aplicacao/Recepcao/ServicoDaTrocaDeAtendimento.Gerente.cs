using CDML.Aplicacao.Financeiro;
using CDML.Dominio.Cadastros;
using CDML.Dominio.Financeiro;
using CDML.Dominio.Recepcao;

namespace CDML.Aplicacao.Recepcao;

/// <summary>
/// v101 (Chefe, 02/12/2026): a troca depois do atendimento ou do pagamento. Trocar por um mais barato é dar desconto: pede a
/// permissão de ajustar o valor; sem ela, a prévia explica e a recepção pede ao gerente (um recado). E o repasse já fechado não
/// se refaz: a diferença vira ajuste no próximo repasse do profissional (<see cref="RepasseDaTroca"/>).
/// </summary>
public sealed partial class ServicoDaTrocaDeAtendimento
{
    public const string AssuntoDoPedido = "Trocar atendimento por um mais barato";

    public Task<Resultado<Guid>> PedirAoGerenteAsync(Guid agendamentoId, Guid tipoId, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDaRecepcao.Agendar, async () =>
        {
            var previa = await TrocaAsync(agendamentoId, tipoId, gravar: false, ct).ConfigureAwait(false);
            if (previa.PedeOGerente is null)
            {
                throw new RegraVioladaException("Esta troca não precisa do gerente: confirme a troca aqui mesmo.", "tipo");
            }

            var a = await ObterAsync(Dados.Ler<Agendamento>().Where(x => x.Id == agendamentoId), "Agendamento não encontrado: recarregue a tela.", null, ct).ConfigureAwait(false);
            var paciente = await Dados.PrimeiroAsync(Dados.Ler<Contraparte>().Where(c => c.Id == a.PacienteId).Select(c => c.Nome), ct).ConfigureAwait(false) ?? "Paciente";
            var profissional = await ContaDoAgendamento.NomeDoProfissionalAsync(Dados, a.ProfissionalId, ct).ConfigureAwait(false);
            var texto = $"{paciente}, {a.Data:dd/MM/yyyy}{(a.SemHorario ? string.Empty : $" às {a.Inicio:HH\\:mm}")} com {profissional}: trocar de {previa.De} "
                + $"({Valor(previa.ValorDe)}) para {previa.Para} ({Valor(previa.ValorPara)}). {previa.PedeOGerente}";
            var pacienteId = a.PacienteId;
            var jaPedido = await Dados.PrimeiroAsync(Dados.Ler<Recado>().Where(r => r.PacienteId == pacienteId && r.Assunto == AssuntoDoPedido && r.Texto == texto
                && r.Situacao == SituacaoDoRecado.Aberto).Select(r => (Guid?)r.Id), ct).ConfigureAwait(false);
            if (jaPedido is { } id) return id; // o mesmo pedido, ainda aberto: não repete

            var recado = Recado.Anotar(new DadosDoRecado(pacienteId, null, null, AssuntoDoPedido, texto, false, DestinoDoRecado.Gerencia, null, UrgenciaDoRecado.Normal, null),
                Autor, Agora);
            Dados.Adicionar(recado);
            Auditar("recepcao.recado", nameof(Recado), recado.Id, $"Pedido ao gerente: {AssuntoDoPedido.ToLowerInvariant()} ({previa.De} para {previa.Para})");
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
            return recado.Id;
        }, ct);

    /// <summary>
    /// A troca por um mais barato (ou sem preço) depois de atendido ou pago, por quem não ajusta valor: a frase que explica.
    /// Antes do atendimento e sem pagamento, a troca é livre para quem agenda.
    /// </summary>
    private string? PedeOGerente(Agendamento a, Titulo? titulo, decimal? valorAntes, decimal? novo)
    {
        if (Usuario.Pode(PermissoesDaRecepcao.AjustarValorDoAtendimento)) return null;
        var atendido = a.Situacao == SituacaoDoAgendamento.Atendido || a.AtendidoEm is not null;
        var pago = (titulo?.Parcelas.Sum(p => p.ValorBaixado) ?? 0m) > 0;
        var atual = titulo?.ValorTotal ?? valorAntes ?? 0m;
        if (!(atendido || pago) || (novo ?? 0m) >= atual) return null;
        return $"Trocar por um atendimento mais barato depois de {(atendido ? "atendido" : "pago")} é como dar desconto: só quem ajusta o valor do atendimento "
            + "(a gerência) faz. Peça ao gerente.";
    }

    /// <summary>
    /// O repasse deste atendimento já foi fechado: a troca não o refaz. A diferença do tipo novo entra como ajuste no próximo
    /// repasse do profissional (só ao gravar); a prévia avisa. Nulo: nada fechado, ou nada muda.
    /// </summary>
    private async Task<string?> RepasseFechadoAsync(Agendamento a, string antes, TipoDeAtendimentoDaAgenda tipo, bool gravar, CancellationToken ct)
    {
        if (await RepasseDaTroca.DiferencaNoFechadoAsync(Dados, a, tipo.Natureza, tipo.CodigoDoProcedimento, tipo.Id, ct).ConfigureAwait(false) is not { } diferenca)
        {
            return null;
        }

        var profissional = await ContaDoAgendamento.NomeDoProfissionalAsync(Dados, a.ProfissionalId, ct).ConfigureAwait(false);
        var (ano, mes) = await RepasseDaTroca.CompetenciaAbertaAsync(Dados, a.ProfissionalId, Hoje, ct).ConfigureAwait(false);
        if (gravar)
        {
            var paciente = await Dados.PrimeiroAsync(Dados.Ler<Contraparte>().Where(c => c.Id == a.PacienteId).Select(c => c.Nome), ct).ConfigureAwait(false) ?? "Paciente";
            var ajuste = await RepasseDaTroca.AjustarAsync(Dados, a.ProfissionalId, diferenca,
                $"Ajuste da troca de {Hoje:dd/MM/yyyy}: {paciente}, atendimento de {a.Data:dd/MM/yyyy}, de {antes} para {tipo.Nome}", Hoje, Autor, Agora, ct).ConfigureAwait(false);
            Auditar("repasse.ajuste.troca", nameof(AjusteDeRepasse), ajuste.Id,
                $"Repasse de {profissional} já fechado para o atendimento de {a.Data:dd/MM/yyyy}: ajuste de {Moeda(diferenca)} em {mes:00}/{ano}", null);
        }

        return $"O repasse de {profissional} deste atendimento já foi fechado: a diferença ({(diferenca > 0 ? "+" : "−")}{Moeda(Math.Abs(diferenca))}) "
            + $"entra como ajuste no repasse de {mes:00}/{ano}.";
    }
}
