using CDML.Aplicacao.Consultorio.Portas;
using CDML.Aplicacao.Financeiro;
using CDML.Aplicacao.Financeiro.Dados;
using CDML.Aplicacao.Financeiro.Servicos;
using CDML.Aplicacao.Portas;
using CDML.Aplicacao.Recepcao;
using CDML.Dominio.Cadastros;
using CDML.Dominio.Consultorio;
using CDML.Dominio.Financeiro;
using CDML.Dominio.Recepcao;

namespace CDML.Aplicacao.Consultorio;

/// <summary>
/// Os atos do consultório. Cada um é um salvamento só, com a trilha no mesmo salvamento. A trilha nunca leva conteúdo clínico
/// (ela é lida pela gerência): diz o que foi feito, não o que foi escrito.
/// </summary>
public sealed class ServicoDoConsultorio(
    IDadosDoFinanceiro dados,
    IUsuarioAtual usuario,
    IRelogio relogio,
    IArmazenamentoDeArquivos arquivos,
    ICobrancaDoParticular cobranca,
    CDML.Aplicacao.Financeiro.Particular.IConsumoDePacote? pacotes = null,
    CDML.Aplicacao.Financeiro.Estoque.ISaidaDeEstoque? estoque = null,
    CDML.Aplicacao.Recepcao.IContaDoAtendimento? contas = null)
    : BaseDoConsultorio(dados, usuario, relogio), IServicoDoConsultorio
{
    public Task<Resultado<ChamadaDoConsultorio>> ChamarAsync(Guid agendamentoId, Guid? salaId, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.Atender, async () =>
        {
            var (a, agenda) = await MeuAgendamentoAsync(agendamentoId, ct).ConfigureAwait(false);
            ChegadaPeloProfissional(a);
            var escolhida = salaId ?? agenda?.SalaPadraoId ?? await SalaSemPadraoAsync(a.ProfissionalId, ct).ConfigureAwait(false)
                ?? throw new RegraVioladaException("Você ainda não tem sala padrão para chamar o paciente: peça à recepção para escolher a sua em Recepção › Salas e painel. Enquanto isso, use Atender.");
            var sala = await ObterAsync(Dados.Ler<SalaDeAtendimento>().Where(s => s.Id == escolhida), "Sala não encontrada: recarregue a tela.", null, ct).ConfigureAwait(false);
            var atendimento = await AbrirOuObterAsync(a, ct).ConfigureAwait(false);
            var (nome, _) = await PacienteAsync(a.PacienteId, ct).ConfigureAwait(false);

            // A mesma chamada da recepção: o painel da TV lê ChamadaDoPaciente (só o primeiro nome com a inicial, e a sala).
            var chamada = ChamadaDoPaciente.Registrar(a, nome, sala, Autor, Agora);
            atendimento.Chamar(Agora);
            Dados.Adicionar(chamada);
            Auditar("consultorio.chamada", nameof(Agendamento), a.Id,
                $"Chamado pelo consultório para {sala.Nome} às {Agora:HH\\:mm}" + (a.Chamadas > 1 ? $" ({a.Chamadas}ª vez)" : string.Empty));
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
            return new ChamadaDoConsultorio(atendimento.Id, chamada.NomeNoPainel, sala.Nome, a.Chamadas);
        }, ct);

    /// <summary>
    /// Sem sala padrão (B53): a sala da última chamada do profissional, se ainda ativa; senão, a única sala ativa da clínica.
    /// Nulo quando não dá para saber (várias salas e nenhuma chamada antes): aí a recusa diz o caminho, sem palpite.
    /// </summary>
    private async Task<Guid?> SalaSemPadraoAsync(Guid profissionalId, CancellationToken ct)
    {
        var ultima = await Dados.PrimeiroAsync(
            from c in Dados.Ler<ChamadaDoPaciente>()
            join ag in Dados.Ler<Agendamento>().Where(x => x.ProfissionalId == profissionalId) on c.AgendamentoId equals ag.Id
            join s in Dados.Ler<SalaDeAtendimento>().Where(x => x.Ativa) on c.SalaId equals s.Id
            orderby c.ChamadaEm descending
            select (Guid?)s.Id, ct).ConfigureAwait(false);
        if (ultima is not null) return ultima;
        var ativas = await Dados.ListarAsync(Dados.Ler<SalaDeAtendimento>().Where(x => x.Ativa).Select(x => x.Id).Take(2), ct).ConfigureAwait(false);
        return ativas.Count == 1 ? ativas[0] : null;
    }

    public Task<Resultado<Guid>> IniciarAsync(Guid agendamentoId, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.Atender, async () =>
        {
            var (a, _) = await MeuAgendamentoAsync(agendamentoId, ct).ConfigureAwait(false);

            // Um atendimento por vez (B22): com outro paciente em atendimento hoje, recusa com a saída, em vez de não fazer nada.
            var outro = await Dados.PrimeiroAsync(
                from at in Dados.Ler<AtendimentoClinico>().Where(x => x.ProfissionalId == a.ProfissionalId && x.Situacao == SituacaoDoAtendimentoClinico.EmAtendimento && x.AgendamentoId != a.Id)
                join ag in Dados.Ler<Agendamento>().Where(x => x.Data == Hoje) on at.AgendamentoId equals ag.Id
                select (Guid?)at.PacienteId, ct).ConfigureAwait(false);
            if (outro is { } pacienteEmAtendimento)
            {
                var (nomeEmAtendimento, _) = await PacienteAsync(pacienteEmAtendimento, ct).ConfigureAwait(false);
                throw new RegraVioladaException($"Finalize o atendimento de {nomeEmAtendimento} antes.", "atendimento");
            }

            ChegadaPeloProfissional(a);
            var atendimento = await AbrirOuObterAsync(a, ct).ConfigureAwait(false);
            atendimento.Iniciar(Agora);
            if (a.Situacao == SituacaoDoAgendamento.Chegou)
            {
                a.IniciarAtendimento(Agora);
            }

            Auditar("consultorio.iniciado", nameof(AtendimentoClinico), atendimento.Id, $"Atendimento iniciado às {Agora:HH\\:mm}");
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
            return atendimento.Id;
        }, ct);

    public Task<Resultado> SalvarEvolucaoAsync(Guid atendimentoId, EvolucaoInformada evolucao, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.Atender, async () =>
        {
            ArgumentNullException.ThrowIfNull(evolucao);
            var at = await MeuAtendimentoAsync(atendimentoId, ct).ConfigureAwait(false);
            at.RegistrarEvolucao(evolucao.Queixa, evolucao.Anamnese, ParaDominio(evolucao.Sinais), evolucao.Texto, evolucao.Cid, Agora);
            Auditar("consultorio.evolucao", nameof(AtendimentoClinico), at.Id, "Evolução gravada");
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
        }, ct);

    public Task<Resultado<AtendimentoFinalizado>> FinalizarAsync(Guid atendimentoId, EvolucaoInformada? ultimaVersao, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.Atender, async () =>
        {
            var at = await MeuAtendimentoAsync(atendimentoId, ct).ConfigureAwait(false);
            if (ultimaVersao is not null && !at.Finalizado)
            {
                at.RegistrarEvolucao(ultimaVersao.Queixa, ultimaVersao.Anamnese, ParaDominio(ultimaVersao.Sinais), ultimaVersao.Texto, ultimaVersao.Cid, Agora);
            }

            at.Finalizar(Autor, Agora);
            var a = await ObterAsync(Dados.Consultar<Agendamento>().Where(x => x.Id == at.AgendamentoId), "Agendamento não encontrado: recarregue a tela.", null, ct).ConfigureAwait(false);

            // O agendamento passa a atendido no MESMO salvamento (a recepção pode já ter marcado: aí fica como está).
            if (a.Situacao is SituacaoDoAgendamento.Chegou or SituacaoDoAgendamento.EmAtendimento)
            {
                a.MarcarAtendido(Autor, Agora);
                Auditar("recepcao.atendido", nameof(Agendamento), a.Id, $"Atendido às {Agora:HH\\:mm} (finalizado no consultório)");
                await RepasseDaTroca.AbaterAsDevolucoesAnterioresAsync(Dados, a, Hoje, Autor, Agora, ct).ConfigureAwait(false);
                await RetornoDoAtendimento.GerarSemSalvarAsync(Dados, a, Autor, Agora, ct).ConfigureAwait(false);
            }

            var aReceber = await cobranca.CobrancaAsync(Dados, a, ct).ConfigureAwait(false);
            var guiaPendente = a.ConvenioId is not null && a.Guia == GuiaDoAtendimento.Pendente ? a.MotivoDaGuiaPendente : null;
            Auditar("consultorio.finalizado", nameof(AtendimentoClinico), at.Id, $"Atendimento finalizado às {Agora:HH\\:mm}"
                + (aReceber is not null ? " · particular" : guiaPendente is not null ? " · convênio, guia pendente para o faturamento" : string.Empty));

            // Ato único: a sessão do pacote entra no MESMO contexto (a porta do Financeiro só adiciona; não salva). O salvamento abaixo
            // grava tudo junto: evolução, atendido, retorno, trilha e a sessão. Se a baixa recusa (pacote esgotado, vencido), a exceção
            // de regra desfaz o ato inteiro e o atendimento continua aberto. É idempotente por agendamento: o clique repetido não baixa
            // outra sessão.
            CDML.Aplicacao.Financeiro.Particular.SessaoDebitada? sessao = null;
            if (pacotes is not null)
            {
                try
                {
                    sessao = await pacotes.BaixarSessaoSemSalvarAsync(a.Id, ct).ConfigureAwait(false);
                }
                catch (RegraVioladaException e)
                {
                    throw new RegraVioladaException($"A sessão do pacote não foi baixada: {e.Message} Nada foi gravado; o atendimento continua aberto.", "pacote");
                }
            }

            // Ato único também com o estoque: o kit do procedimento sai no MESMO salvamento (a porta do Financeiro só adiciona). Falta de
            // saldo não trava o atendimento (o item fica com aviso de saldo negativo). Qualquer outra falha do estoque também NÃO trava o
            // médico (revisão do UX): o atendimento fecha sem o kit e a falha fica na trilha para o estoque acertar. Idempotente por
            // agendamento: o finalizar repetido não tira o kit de novo.
            IReadOnlyList<CDML.Aplicacao.Financeiro.Estoque.InsumoBaixado> insumos = [];
            string? kitNaoBaixado = null;
            if (estoque is not null)
            {
                try
                {
                    insumos = await estoque.BaixarKitSemSalvarAsync(a.Id, ct).ConfigureAwait(false);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    insumos = [];
                    kitNaoBaixado = e is RegraVioladaException ? e.Message : "falha ao ler o estoque";
                }
            }

            if (kitNaoBaixado is not null)
            {
                Auditar("consultorio.kit-nao-baixado", nameof(AtendimentoClinico), at.Id, $"Kit do procedimento NÃO baixado do estoque ({kitNaoBaixado}): dar a saída à mão no Estoque");
            }

            if (insumos.Count > 0)
            {
                Auditar("consultorio.kit-baixado", nameof(AtendimentoClinico), at.Id, $"Kit do procedimento baixado do estoque: {insumos.Count} {(insumos.Count == 1 ? "item" : "itens")}");
            }

            // Coberto por pacote: o balcão não cobra a consulta de novo (a tela diz a verdade).
            if (sessao is not null && aReceber is not null)
            {
                aReceber = new CobrancaDoAtendimento(true, null, sessao.Pacote,
                    $"Coberto pelo pacote {sessao.Pacote} (sessão {sessao.Usadas} de {sessao.Total}): nada a cobrar no balcão.");
            }
            else if (aReceber is not null && contas is not null)
            {
                // Rodada v13 (dono): o particular paga ao marcar ou na chegada, nunca depois. O finalizar não manda cobrança nova ao
                // balcão: a porta do Financeiro lança, no MESMO salvamento, só o que ficou devendo (o todo, se nada foi pago; o EXTRA
                // que o médico acrescentou, se a consulta já foi paga). Isso vira conta a receber e a recepção recebe na saída. Falha
                // da porta não trava o médico (como o kit): o atendimento fecha e a falha vai para a trilha.
                decimal? lancado = null;
                string? contaNaoLancada = null;
                try
                {
                    lancado = await contas.LancarNaFinalizacaoSemSalvarAsync(a.Id, ct).ConfigureAwait(false);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    contaNaoLancada = e is RegraVioladaException ? e.Message : "falha ao lançar a conta";
                }

                if (contaNaoLancada is not null)
                {
                    Auditar("consultorio.conta-nao-lancada", nameof(AtendimentoClinico), at.Id,
                        $"Conta do atendimento NÃO lançada ({contaNaoLancada}): a recepção confere no balcão");
                    aReceber = aReceber with { Frase = "A conta do atendimento não foi lançada: a recepção confere no balcão." };
                }
                else if (lancado is > 0m)
                {
                    aReceber = aReceber with
                    {
                        ValorDaTabela = lancado,
                        Frase = $"R$ {lancado.Value.ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("pt-BR"))} a receber na saída, na recepção.",
                    };
                }
                else
                {
                    // Nada lançado: já estava pago, ou o balcão ainda não tem a categoria da receita (aí cobra o todo na saída). Nos dois
                    // casos a recepção confere na saída; a frase não promete "pago".
                    aReceber = aReceber with { Frase = "Nada novo lançado: a recepção confere na saída se falta receber algo." };
                }
            }

            await Dados.SalvarAsync(ct).ConfigureAwait(false);
            return new AtendimentoFinalizado(at.Id, at.FinalizadoEm!.Value, aReceber, guiaPendente, sessao, insumos);
        }, ct);

    public Task<Resultado<Guid>> AdicionarAdendoAsync(Guid atendimentoId, string? texto, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.Atender, async () =>
        {
            var at = await MeuAtendimentoAsync(atendimentoId, ct).ConfigureAwait(false);
            var adendo = AdendoDaEvolucao.Registrar(at, texto, AutorClinico, Agora);
            Dados.Adicionar(adendo);
            Auditar("consultorio.adendo", nameof(AtendimentoClinico), at.Id, "Adendo acrescentado à evolução");
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
            return adendo.Id;
        }, ct);

    public Task<Resultado<Guid>> PrescreverAsync(Guid atendimentoId, IReadOnlyList<string>? itens, string? orientacoes, CancellationToken ct = default) =>
        PrescreverAsync(atendimentoId, itens, orientacoes, false, ct);

    /// <summary>
    /// A receita. Item que bate com uma alergia ativa do paciente pede confirmação (<paramref name="confirmouAlergia"/>): sem ela,
    /// volta a falha com o campo "alergia" e a frase; com ela, emite e a trilha registra que o alerta foi confirmado.
    /// </summary>
    public Task<Resultado<Guid>> PrescreverAsync(Guid atendimentoId, IReadOnlyList<string>? itens, string? orientacoes, bool confirmouAlergia, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.Atender, async () =>
            await PrescreverAsync(OrigemDoDocumento.DoAtendimento(await MeuAtendimentoAsync(atendimentoId, ct).ConfigureAwait(false)), itens, orientacoes, confirmouAlergia, ct)
                .ConfigureAwait(false), ct);

    /// <summary>A receita sem atendimento (Documentos › Novo documento): a mesma regra, inclusive o alerta de alergia.</summary>
    public Task<Resultado<Guid>> PrescreverSemAtendimentoAsync(Guid pacienteId, IReadOnlyList<string>? itens, string? orientacoes, bool confirmouAlergia, CancellationToken ct = default) =>
        PrescreverSemAtendimentoAsync(pacienteId, itens, orientacoes, confirmouAlergia, null, ct);

    /// <summary>Com quem assina escolhido (documentos profissionais): o Master emite em nome do profissional.</summary>
    public Task<Resultado<Guid>> PrescreverSemAtendimentoAsync(Guid pacienteId, IReadOnlyList<string>? itens, string? orientacoes, bool confirmouAlergia, Guid? assinanteId,
        CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.Atender, async () =>
            await PrescreverAsync(await SemAtendimentoAsync(pacienteId, assinanteId, ct).ConfigureAwait(false), itens, orientacoes, confirmouAlergia, ct).ConfigureAwait(false), ct);

    private async Task<Guid> PrescreverAsync(OrigemDoDocumento o, IReadOnlyList<string>? itens, string? orientacoes, bool confirmouAlergia, CancellationToken ct)
    {
        orientacoes = await PreencherMarcadoresAsync(orientacoes, o, Hoje, null, null, null, ct).ConfigureAwait(false);
        var p = Prescricao.Emitir(o, itens, orientacoes, AutorClinico, Agora);
        var alertas = await ConsultasDoClinico.AlergiasQueBatemAsync(Dados, o.PacienteId, p.Itens, ct).ConfigureAwait(false);
        if (alertas.Count > 0 && !confirmouAlergia)
        {
            throw new RegraVioladaException("Atenção: o paciente tem alergia registrada a " + string.Join(", ", alertas.Select(a => a.Alergia).Distinct())
                + ". Confira a receita e confirme para emitir.", "alergia");
        }

        if (alertas.Count > 0)
        {
            AuditarDocumento("consultorio.alerta-de-alergia", o, "Receita emitida com alerta de alergia confirmado pelo profissional");
        }

        Dados.Adicionar(p);
        var (pac, _) = await PacienteAsync(o.PacienteId, ct).ConfigureAwait(false);
        await RegistrarNaCentralAsync(TipoNaCentral.Receita, p.Id, o, "Receita",
            CentralDeDocumentos.Conteudo("Receita", pac, Hoje, CentralDeDocumentos.Numerados(p.Itens).Concat(p.Orientacoes is null ? [] : [string.Empty, "Orientações: " + p.Orientacoes]), AutorClinico.Nome),
            ct).ConfigureAwait(false);
        AuditarDocumento("consultorio.prescricao", o, $"Prescrição emitida ({p.Itens.Count} {(p.Itens.Count == 1 ? "item" : "itens")})"
            + (o.AtendimentoId is null ? " sem atendimento" : string.Empty));
        await Dados.SalvarAsync(ct).ConfigureAwait(false);
        return p.Id;
    }

    public Task<Resultado<Guid>> SalvarModeloAsync(Guid? modeloId, ModeloInformado modelo, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.Atender, async () =>
        {
            ArgumentNullException.ThrowIfNull(modelo);
            var eu = await ExigirProfissionalAsync(ct).ConfigureAwait(false);
            if (modeloId is { } id)
            {
                var m = await MeuModeloAsync(id, eu.Id, ct).ConfigureAwait(false);
                m.Alterar(modelo.Nome, modelo.Itens, modelo.Orientacoes, Agora);
                await Dados.SalvarAsync(ct).ConfigureAwait(false);
                return m.Id;
            }

            var novo = ModeloDePrescricao.Criar(eu.Id, modelo.Nome, modelo.Itens, modelo.Orientacoes, Agora);
            Dados.Adicionar(novo);
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
            return novo.Id;
        }, ct);

    public Task<Resultado> ArquivarModeloAsync(Guid modeloId, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.Atender, async () =>
        {
            var eu = await ExigirProfissionalAsync(ct).ConfigureAwait(false);
            var m = await MeuModeloAsync(modeloId, eu.Id, ct).ConfigureAwait(false);
            m.Arquivar(Agora);
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
        }, ct);

    public Task<Resultado<AtestadoNaTela>> EmitirAtestadoAsync(Guid atendimentoId, AtestadoInformado atestado, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.Atender, async () =>
        {
            var at = await MeuAtendimentoAsync(atendimentoId, ct).ConfigureAwait(false);
            var data = await Dados.PrimeiroAsync(Dados.Ler<Agendamento>().Where(x => x.Id == at.AgendamentoId).Select(x => (DateOnly?)x.Data), ct).ConfigureAwait(false) ?? Hoje;
            return await EmitirAtestadoAsync(OrigemDoDocumento.DoAtendimento(at), data, atestado, ct).ConfigureAwait(false);
        }, ct);

    /// <summary>O atestado sem atendimento: data de hoje; o CID só com a autorização, como no atendimento.</summary>
    public Task<Resultado<AtestadoNaTela>> EmitirAtestadoSemAtendimentoAsync(Guid pacienteId, AtestadoInformado atestado, CancellationToken ct = default) =>
        EmitirAtestadoSemAtendimentoAsync(pacienteId, atestado, null, ct);

    /// <summary>Com quem assina escolhido (documentos profissionais): o Master emite em nome do profissional.</summary>
    public Task<Resultado<AtestadoNaTela>> EmitirAtestadoSemAtendimentoAsync(Guid pacienteId, AtestadoInformado atestado, Guid? assinanteId, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.Atender, async () =>
            await EmitirAtestadoAsync(await SemAtendimentoAsync(pacienteId, assinanteId, ct).ConfigureAwait(false), Hoje, atestado, ct).ConfigureAwait(false), ct);

    private async Task<AtestadoNaTela> EmitirAtestadoAsync(OrigemDoDocumento o, DateOnly data, AtestadoInformado atestado, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(atestado);
        var observacao = await PreencherMarcadoresAsync(atestado.Observacao, o, data, Atestado.CidQueVai(atestado.Cid, atestado.CidAutorizadoPeloPaciente),
            atestado.Dias, null, ct).ConfigureAwait(false);
        var e = Atestado.Emitir(o, data, atestado.Dias, atestado.Cid, atestado.CidAutorizadoPeloPaciente, observacao, AutorClinico, Agora);
        Dados.Adicionar(e);
        var (pacienteDoAtestado, _) = await PacienteAsync(o.PacienteId, ct).ConfigureAwait(false);
        await RegistrarNaCentralAsync(TipoNaCentral.Atestado, e.Id, o, "Atestado médico",
            CentralDeDocumentos.Conteudo("Atestado médico", pacienteDoAtestado, data,
                [$"Afastamento: {(e.Dias == 1 ? "1 dia" : $"{e.Dias} dias")}" + (e.Cid is null ? string.Empty : $" · CID {e.Cid} (autorizado pelo paciente)"), e.Observacao ?? string.Empty],
                AutorClinico.Nome, $"Nº {e.Codigo}"),
            ct).ConfigureAwait(false);
        AuditarDocumento("consultorio.atestado", o, $"Atestado {e.Codigo} emitido" + (o.AtendimentoId is null ? " sem atendimento" : string.Empty));
        await Dados.SalvarAsync(ct).ConfigureAwait(false);
        return await NaTelaAsync(e, o.ProfissionalId, ct).ConfigureAwait(false);
    }

    public Task<Resultado<DeclaracaoDeComparecimento>> EmitirDeclaracaoAsync(Guid atendimentoId, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.Atender, async () =>
        {
            var at = await MeuAtendimentoAsync(atendimentoId, ct).ConfigureAwait(false);
            var a = await ObterAsync(Dados.Ler<Agendamento>().Where(x => x.Id == at.AgendamentoId), "Agendamento não encontrado.", null, ct).ConfigureAwait(false);
            var config = await ConfiguracaoAsync(ct).ConfigureAwait(false);
            var c = await ObterAsync(Dados.Ler<Contraparte>().Where(x => x.Id == a.PacienteId), "Paciente não encontrado.", null, ct).ConfigureAwait(false);
            var f = await Dados.PrimeiroAsync(Dados.Ler<Paciente>().Where(x => x.Id == a.PacienteId), ct).ConfigureAwait(false);

            // A regra da recepção (ServicoDoAtendimento.EmitirDeclaracaoAsync): quem veio, da chegada à saída, sem dado clínico.
            var declaracao = RegrasDaDeclaracao.Montar(a, Paciente.NomeParaChamar(c.Nome, f?.NomeSocial), f?.DataDeNascimento, config, AutorClinico.Nome, Agora);
            Dados.Adicionar(DeclaracaoEmitida.Registrar(a, declaracao.Codigo, Autor, Agora));
            await RegistrarNaCentralAsync(TipoNaCentral.DeclaracaoDeComparecimento, a.Id, OrigemDoDocumento.DoAtendimento(at), "Declaração de comparecimento",
                CentralDeDocumentos.Conteudo("Declaração de comparecimento", declaracao.Paciente, declaracao.Data,
                    [declaracao.Saida is { } saiu ? $"Compareceu das {declaracao.Chegada:HH\\:mm} às {saiu:HH\\:mm}." : $"Compareceu a partir das {declaracao.Chegada:HH\\:mm}."], AutorClinico.Nome, $"Nº {declaracao.Codigo}"),
                ct).ConfigureAwait(false);
            Auditar("recepcao.declaracao", nameof(Agendamento), a.Id, $"Declaração de comparecimento {declaracao.Codigo} emitida pelo consultório");
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
            return declaracao;
        }, ct);

    public Task<Resultado<Guid>> PedirExameAsync(Guid atendimentoId, PedidoDeExameInformado pedido, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.Atender, async () =>
            await PedirExameAsync(OrigemDoDocumento.DoAtendimento(await MeuAtendimentoAsync(atendimentoId, ct).ConfigureAwait(false)), pedido, ct).ConfigureAwait(false), ct);

    /// <summary>O pedido de exame sem atendimento: o mesmo catálogo (a recepção encaminha).</summary>
    public Task<Resultado<Guid>> PedirExameSemAtendimentoAsync(Guid pacienteId, PedidoDeExameInformado pedido, CancellationToken ct = default) =>
        PedirExameSemAtendimentoAsync(pacienteId, pedido, null, ct);

    /// <summary>Com quem assina escolhido (documentos profissionais): o Master emite em nome do profissional.</summary>
    public Task<Resultado<Guid>> PedirExameSemAtendimentoAsync(Guid pacienteId, PedidoDeExameInformado pedido, Guid? assinanteId, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.Atender, async () =>
            await PedirExameAsync(await SemAtendimentoAsync(pacienteId, assinanteId, ct).ConfigureAwait(false), pedido, ct).ConfigureAwait(false), ct);

    private async Task<Guid> PedirExameAsync(OrigemDoDocumento o, PedidoDeExameInformado pedido, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(pedido);
        var exame = pedido.Exame;
        if (pedido.TipoDeAtendimentoId is { } tipoId)
        {
            // O antigo exame em parceria (saiu do sistema) não está mais no catálogo.
            var tipo = await ObterAsync(Dados.Ler<TipoDeAtendimentoDaAgenda>().Where(t => t.Id == tipoId && t.Ativo && t.Local != LocalDoAtendimento.EmParceria),
                    "Este exame saiu do catálogo: escolha outro ou escreva o nome.", "exame", ct)
                .ConfigureAwait(false);
            exame = string.IsNullOrWhiteSpace(exame) ? tipo.Nome : exame;
        }

        var indicacao = await PreencherMarcadoresAsync(pedido.Indicacao, o, Hoje, null, null, string.IsNullOrWhiteSpace(exame) ? null : [exame], ct).ConfigureAwait(false);
        var p = PedidoDeExame.Registrar(o, pedido.TipoDeAtendimentoId, exame, indicacao, AutorClinico, Agora);
        Dados.Adicionar(p);
        var (pacienteDoExame, _) = await PacienteAsync(o.PacienteId, ct).ConfigureAwait(false);
        await RegistrarNaCentralAsync(TipoNaCentral.PedidoDeExame, p.Id, o, $"Pedido de exame: {p.Exame}",
            CentralDeDocumentos.Conteudo("Pedido de exame", pacienteDoExame, Hoje, [p.Exame + (p.Indicacao is null ? string.Empty : $" — {p.Indicacao}")], AutorClinico.Nome),
            ct).ConfigureAwait(false);
        AuditarDocumento("consultorio.exame", o, "Pedido de exame registrado"
            + (o.AtendimentoId is null ? " sem atendimento" : string.Empty));
        await Dados.SalvarAsync(ct).ConfigureAwait(false);
        return p.Id;
    }

    public Task<Resultado<Guid>> AvaliarRegiaoAsync(Guid atendimentoId, AvaliacaoDaRegiao avaliacao, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.Atender, async () =>
        {
            ArgumentNullException.ThrowIfNull(avaliacao);
            var at = await MeuAtendimentoAsync(atendimentoId, ct).ConfigureAwait(false);
            if (at.Finalizado)
            {
                // Depois de assinado: adendo ao exame (registro novo, com data, hora e autor). O assinado fica como estava.
                var adendo = AdendoAoExamePorRegiao.Registrar(at, avaliacao.Regiao, avaliacao.Achado, avaliacao.Lado, avaliacao.Estado, avaliacao.Conduta, AutorClinico, Agora);
                Dados.Adicionar(adendo);
                // Sem a região nem o achado na trilha (conteúdo clínico): a auditoria da gestão mostra só que houve o adendo.
                Auditar("consultorio.regiao-adendo", nameof(AtendimentoClinico), at.Id, "Adendo ao exame por região");
                await Dados.SalvarAsync(ct).ConfigureAwait(false);
                return adendo.Id;
            }

            var existente = await Dados.PrimeiroAsync(Dados.Consultar<AchadoPorRegiao>().Where(x => x.AtendimentoId == at.Id && x.Regiao == avaliacao.Regiao), ct)
                .ConfigureAwait(false);
            AchadoPorRegiao achado;
            if (existente is null)
            {
                achado = AchadoPorRegiao.Registrar(at, avaliacao.Regiao, avaliacao.Achado, avaliacao.Lado, avaliacao.Estado, avaliacao.Conduta, AutorClinico, Agora);
                Dados.Adicionar(achado);
            }
            else
            {
                existente.Alterar(at, avaliacao.Achado, avaliacao.Lado, avaliacao.Estado, avaliacao.Conduta, AutorClinico, Agora);
                achado = existente;
            }

            // A trilha diz só que houve o exame por região: a região, o estado e o achado (dado clínico) ficam no prontuário (a
            // auditoria da gestão não mostra conteúdo clínico, dono 25/11/2026).
            Auditar(existente is null ? "consultorio.regiao-avaliada" : "consultorio.regiao-corrigida", nameof(AtendimentoClinico), at.Id,
                existente is null ? "Exame por região registrado" : "Exame por região corrigido");
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
            return achado.Id;
        }, ct);

    public Task<Resultado<Guid>> RegistrarResultadoAsync(Guid atendimentoId, ResultadoInformado resultado, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.Atender, async () =>
        {
            ArgumentNullException.ThrowIfNull(resultado);
            var at = await MeuAtendimentoAsync(atendimentoId, ct).ConfigureAwait(false);
            var tipo = await ObterAsync(Dados.Ler<TipoDeAtendimentoDaAgenda>().Where(t => t.Id == resultado.TipoDeExameId), "Escolha o exame.", "exame", ct).ConfigureAwait(false);
            var r = ResultadoDeExame.Registrar(at.PacienteId, tipo, at.Id, resultado.RealizadoEm, resultado.Valor, resultado.Resumo, resultado.LaudadoPor, AutorClinico, Agora, Hoje);
            Dados.Adicionar(r);
            // A trilha diz o exame e a data; o valor e a leitura (dado clínico) ficam só no prontuário.
            Auditar("consultorio.resultado-de-exame", nameof(AtendimentoClinico), at.Id, $"Resultado de exame de {r.RealizadoEm:dd/MM/yyyy} lançado");
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
            return r.Id;
        }, ct);

    public Task<Resultado<Guid>> AnexarAsync(AnexoInformado anexo, Stream conteudo, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.Anexar, async () =>
        {
            ArgumentNullException.ThrowIfNull(anexo);
            ArgumentNullException.ThrowIfNull(conteudo);
            AnexoDoPaciente.ConferirAntes(anexo.Tipo, anexo.DataDoDocumento, Hoje, conteudo.CanSeek ? conteudo.Length : null);
            await ObterAsync(Dados.Ler<Contraparte>().Where(c => c.Id == anexo.PacienteId), "Paciente não encontrado: recarregue a tela.", null, ct).ConfigureAwait(false);
            if (anexo.AtendimentoId is { } atId && !await Dados.ExisteAsync(Dados.Ler<AtendimentoClinico>().Where(a => a.Id == atId && a.PacienteId == anexo.PacienteId), ct).ConfigureAwait(false))
            {
                throw new RegraVioladaException("O atendimento não é deste paciente: recarregue a tela.", "atendimento");
            }

            if (anexo.AgendamentoId is { } agId && !await Dados.ExisteAsync(Dados.Ler<Agendamento>().Where(a => a.Id == agId && a.PacienteId == anexo.PacienteId), ct).ConfigureAwait(false))
            {
                throw new RegraVioladaException("O horário não é deste paciente: recarregue a tela.", "agendamento");
            }

            // Pentest 20/11: só PDF, JPG ou PNG, pela extensão E pelos primeiros bytes; o tipo gravado vem do arquivo, nunca do
            // que o navegador declarou (ArquivoAceito, a regra única).
            var (corpo, inicio) = await LerOInicioAsync(conteudo, ct).ConfigureAwait(false);
            if (ArquivoAceito.Recusa(anexo.NomeOriginal, inicio) is { } recusa)
            {
                throw new RegraVioladaException(recusa, "arquivo");
            }

            // O arquivo vai primeiro para a porta de arquivos (que nunca apaga); o registro na ficha é o salvamento do ato.
            var guardado = await arquivos.GuardarAsync(corpo, anexo.NomeOriginal, ArquivoAceito.TipoDeConteudo(anexo.NomeOriginal)!, ct).ConfigureAwait(false);
            var a = AnexoDoPaciente.Registrar(anexo.PacienteId, anexo.AtendimentoId, anexo.Tipo, anexo.Descricao, anexo.DataDoDocumento, guardado.Chave,
                guardado.NomeOriginal, guardado.TipoDeConteudo, guardado.Tamanho, guardado.Sha256, Hoje, Autor, Agora);
            Dados.Adicionar(a);
            Auditar("consultorio.anexo", nameof(AnexoDoPaciente), a.Id, $"Arquivo anexado à ficha ({RotulosDoConsultorio.Rotulo(a.Tipo).ToLowerInvariant()})");
            if (anexo.AgendamentoId is { } doHorario)
            {
                // v100: a trilha do horário diz quem anexou e quando (o nome do arquivo, que pode dizer o exame, fica só na ficha).
                a.LigarAoAgendamento(doHorario);
                Auditar("recepcao.exame-trazido", nameof(Agendamento), doHorario, "Exame do paciente anexado ao horário");
            }
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
            return a.Id;
        }, ct);

    /// <summary>Os primeiros bytes (para conferir o formato) e o arquivo inteiro de novo do começo. O envio da tela não volta atrás
    /// (não é "seekable"): lido uma vez na memória, até o limite do anexo.</summary>
    private static async Task<(Stream Corpo, byte[] Inicio)> LerOInicioAsync(Stream conteudo, CancellationToken ct)
    {
        var corpo = conteudo;
        if (!conteudo.CanSeek)
        {
            var memoria = new MemoryStream();
            await conteudo.CopyToAsync(memoria, ct).ConfigureAwait(false);
            corpo = memoria;
        }

        corpo.Position = 0;
        var inicio = new byte[ArquivoAceito.BytesDoInicio];
        var lidos = await corpo.ReadAtLeastAsync(inicio, inicio.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false);
        corpo.Position = 0;
        return (corpo, inicio[..lidos]);
    }

    public Task<Resultado> SalvarResumoClinicoAsync(Guid pacienteId, ResumoClinicoInformado resumo, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoConsultorio.Atender, async () =>
        {
            ArgumentNullException.ThrowIfNull(resumo);
            await ExigirProfissionalAsync(ct).ConfigureAwait(false);
            await ObterAsync(Dados.Ler<Contraparte>().Where(c => c.Id == pacienteId), "Paciente não encontrado: recarregue a tela.", null, ct).ConfigureAwait(false);
            var r = await Dados.PrimeiroAsync(Dados.Consultar<ResumoClinicoDoPaciente>().Where(x => x.Id == pacienteId), ct).ConfigureAwait(false);
            if (r is null)
            {
                r = ResumoClinicoDoPaciente.Novo(pacienteId);
                Dados.Adicionar(r);
            }

            r.Atualizar(resumo.Alergias, resumo.MedicamentosEmUso, AutorClinico, Agora);

            // As alergias agora são a lista estruturada: o texto que ainda chega por aqui vira um item ativo (uma vez), e o resumo lê a lista.
            if (r.Alergias is { } texto)
            {
                var ativas = await Dados.ListarAsync(Dados.Ler<ProblemaDoPaciente>()
                    .Where(x => x.PacienteId == pacienteId && x.Tipo == TipoDeProblema.Alergia && x.Situacao == SituacaoDoProblema.Ativo).Select(x => x.Descricao), ct).ConfigureAwait(false);
                if (!ativas.Any(x => string.Equals(x, texto, StringComparison.OrdinalIgnoreCase)))
                {
                    Dados.Adicionar(ProblemaDoPaciente.Registrar(pacienteId, TipoDeProblema.Alergia, texto.Length > ProblemaDoPaciente.DescricaoMaxima ? texto[..ProblemaDoPaciente.DescricaoMaxima] : texto,
                        null, Autor, Agora));
                }
            }

            Auditar("consultorio.resumo", nameof(Contraparte), pacienteId, "Resumo clínico atualizado (alergias e medicamentos em uso)");
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
        }, ct);

    /// <summary>O agendamento de hoje do profissional logado, para chamar ou iniciar.</summary>
    private async Task<(Agendamento Agendamento, AgendaDoProfissional? Agenda)> MeuAgendamentoAsync(Guid agendamentoId, CancellationToken ct)
    {
        var eu = await ExigirProfissionalAsync(ct).ConfigureAwait(false);
        var a = await ObterAsync(Dados.Consultar<Agendamento>().Where(x => x.Id == agendamentoId), "Agendamento não encontrado: recarregue a tela.", null, ct).ConfigureAwait(false);
        if (a.ProfissionalId != eu.Id)
        {
            throw new SemPermissaoException("Este paciente é de outro profissional: você atende só os seus.");
        }

        var agenda = await Dados.PrimeiroAsync(Dados.Ler<AgendaDoProfissional>().Where(x => x.Id == a.ProfissionalId), ct).ConfigureAwait(false);
        return (a, agenda);
    }

    /// <summary>
    /// Decisão do dono (20/11/2026): o médico não depende da recepção marcar "Chegou" e NUNCA é travado por pagamento (cobrar e
    /// registrar como pagou é da recepção, que recebe o aviso). O Chamar e o Atender do consultório registram a chegada do paciente
    /// de hoje (marcado ou confirmado); a trilha diz "chegada registrada pelo profissional". Quem não assina (Master e Gerente) já
    /// parou em ExigirProfissionalAsync.
    /// </summary>
    private void ChegadaPeloProfissional(Agendamento a)
    {
        if (!a.Aberto)
        {
            return;
        }

        a.RegistrarChegada(Hoje, Autor, Agora);
        Auditar("recepcao.chegada", nameof(Agendamento), a.Id, $"Chegada registrada pelo profissional às {Agora:HH\\:mm}");
    }

    /// <summary>O atendimento do agendamento; abre se ainda não existe (o índice único segura o clique em dobro).</summary>
    private async Task<AtendimentoClinico> AbrirOuObterAsync(Agendamento a, CancellationToken ct)
    {
        var existente = await Dados.PrimeiroAsync(Dados.Consultar<AtendimentoClinico>().Where(x => x.AgendamentoId == a.Id), ct).ConfigureAwait(false);
        if (existente is not null)
        {
            return existente;
        }

        var novo = AtendimentoClinico.Abrir(a, Hoje, Autor, Agora);
        Dados.Adicionar(novo);
        return novo;
    }

    private async Task<ModeloDePrescricao> MeuModeloAsync(Guid id, Guid profissionalId, CancellationToken ct)
    {
        var m = await ObterAsync(Dados.Consultar<ModeloDePrescricao>().Where(x => x.Id == id), "Modelo não encontrado: recarregue a tela.", null, ct).ConfigureAwait(false);
        return m.ProfissionalId == profissionalId ? m : throw new SemPermissaoException("Este modelo é de outro profissional.");
    }

    private async Task<AtestadoNaTela> NaTelaAsync(Atestado e, Guid profissionalId, CancellationToken ct)
    {
        var (paciente, _) = await PacienteAsync(e.PacienteId, ct).ConfigureAwait(false);
        var prof = await Dados.PrimeiroAsync(Dados.Ler<Dominio.Faturamento.ProfissionalDaClinica>().Where(p => p.Id == profissionalId), ct).ConfigureAwait(false);
        var config = await ConfiguracaoAsync(ct).ConfigureAwait(false);
        return ConsultasDoConsultorio.AtestadoNaTela(e, paciente, prof, config);
    }

    protected override string FraseDeRepetido(string? indice) => indice switch
    {
        _ when indice?.Contains("AgendamentoId", StringComparison.Ordinal) == true => "Este atendimento acabou de ser aberto (clique repetido). Recarregue a fila.",
        _ => base.FraseDeRepetido(indice),
    };
}

/// <summary>
/// A declaração de comparecimento montada do agendamento, para a recepção e o consultório: chegada; saída registrada, ou a hora do
/// atendido; sem as duas, a saída fica nula ("a partir das HH:mm", D6 de 01/12/2026); código pelo ano e o agendamento.
/// </summary>
public static class RegrasDaDeclaracao
{
    public static DeclaracaoDeComparecimento Montar(Agendamento a, string paciente, DateOnly? nascimento, ConfiguracaoDoFinanceiro config, string emitidaPor, DateTimeOffset agora)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(config);
        if (a.ChegouEm is not { } chegou)
        {
            throw new RegraVioladaException("A declaração de comparecimento é de quem veio: a recepção registra a chegada primeiro.", "situacao");
        }

        var saida = a.SaiuEm ?? a.AtendidoEm;
        var codigo = $"{agora:yyyy}-{a.Id.ToString("N")[..8].ToUpperInvariant()}";
        return new DeclaracaoDeComparecimento(codigo, paciente, nascimento, a.Data,
            TimeOnly.FromDateTime(chegou.ToOffset(agora.Offset).DateTime), saida is { } s ? TimeOnly.FromDateTime(s.ToOffset(agora.Offset).DateTime) : null,
            config.NomeDaClinica ?? config.RazaoSocial ?? "Clínica", config.EnderecoNoRecibo, config.TelefoneDaClinica,
            config.DocumentoDoRecebedor is { } doc ? DocumentoFiscal.Ler(doc).Formatado : null, emitidaPor, agora);
    }
}
