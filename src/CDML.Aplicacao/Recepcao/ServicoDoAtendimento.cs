using CDML.Aplicacao.Faturamento;
using CDML.Aplicacao.Faturamento.Servicos;
using CDML.Aplicacao.Financeiro;
using CDML.Aplicacao.Financeiro.Dados;
using CDML.Aplicacao.Portas;
using CDML.Dominio.Cadastros;
using CDML.Dominio.Faturamento;
using CDML.Dominio.Financeiro;
using CDML.Dominio.Recepcao;

namespace CDML.Aplicacao.Recepcao;

/// <summary>
/// O dia do paciente na clínica: chegada (com a conferência do telefone e da carteirinha), atendimento, falta, a declaração
/// de comparecimento e a entrega ao faturamento. Atendimento de convênio marcado atendido cria o rascunho da guia pelo
/// caso de uso do faturamento (ServicoDeGuias.AdicionarRascunhoAsync) no MESMO salvamento; se o rascunho não puder nascer, o
/// atendimento fica atendido com "guia pendente" e o motivo, e o faturamento resolve (docs/decisoes/recepcao.md).
/// </summary>
public sealed class ServicoDoAtendimento(IDadosDoFinanceiro dados, IUsuarioAtual usuario, IRelogio relogio, ICalendarioDeDiasUteis calendario)
    : BaseDaRecepcao(dados, usuario, relogio, calendario), IServicoDoAtendimento
{
    /// <summary>Quantas vezes o salvamento tenta de novo quando outra guia pegou o mesmo número no mesmo instante.</summary>
    private const int Tentativas = 5;

    public Task<Resultado> DesfazerChegadaAsync(Guid agendamentoId, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDaRecepcao.RegistrarChegada, async () =>
        {
            var a = await AgendamentoAsync(agendamentoId, ct).ConfigureAwait(false);
            var registrada = a.ChegouEm?.ToOffset(Agora.Offset);
            var porQuem = a.ChegadaPorNome;
            a.DesfazerChegada(Autor, Agora);
            Auditar("recepcao.chegada-desfeita", nameof(Agendamento), a.Id,
                $"Chegada desfeita (registrada às {registrada:HH\\:mm}{(porQuem is null ? null : $" por {porQuem}")}); o horário volta a {(a.Situacao == SituacaoDoAgendamento.Confirmado ? "confirmado" : "agendado")}");
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
        }, ct);

    public Task<Resultado> RegistrarChegadaAsync(Guid agendamentoId, ConferenciaDaChegada conferencia, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDaRecepcao.RegistrarChegada, async () =>
        {
            ArgumentNullException.ThrowIfNull(conferencia);
            // Os padrões do primeiro uso antes de qualquer mudança (a categoria da receita da conta prevista abaixo), salvos logo.
            if (await CDML.Aplicacao.Implantacao.PadroesDoPrimeiroUso.GarantirDoBalcaoAsync(Dados, Autor, Agora, Hoje, Trilha, gaveta: false, ct).ConfigureAwait(false))
            {
                await Dados.SalvarAsync(ct).ConfigureAwait(false);
            }

            var a = await AgendamentoAsync(agendamentoId, ct).ConfigureAwait(false);

            // Tudo o que pode recusar vem antes de qualquer mudança: a chegada, o telefone e a carteirinha entram juntos ou nada entra.
            a.ConferirChegada(Hoje);
            // v92: escolher o cartão ou a assistência sem ANS é ficar no particular, com a tabela dele.
            var (convenioNovo, tabelaNova) = await ConvenioSemTiss.SepararAsync(Dados, conferencia.ConvenioId, ct).ConfigureAwait(false);
            if (conferencia.TrocarConvenio && (convenioNovo != a.ConvenioId || tabelaNova != a.TabelaDoConvenioId))
            {
                if (conferencia.ConvenioId is { } novo)
                {
                    await ObterAsync(Dados.Ler<ConvenioDeFaturamento>().Where(c => c.Id == novo && c.Situacao == SituacaoDoConvenio.Ativo),
                        "Este convênio não está ativo: escolha outro, ou particular.", "convenio", ct).ConfigureAwait(false);
                }

                var trocouATabela = convenioNovo is null && a.ConvenioId is null && tabelaNova != a.TabelaDoConvenioId;
                a.TrocarConvenio(convenioNovo, tabelaNova);
                if (trocouATabela)
                {
                    // Particular que passou a outra tabela (cartão): a conta prevista sem pagamento sai e entra de novo pelo preço novo.
                    await ContaDoAgendamento.RefazerPrevistaAsync(Dados, a, Autor, Agora, Hoje, Trilha, ct).ConfigureAwait(false);
                }
                else
                {
                    await AlinharContaDoAtendimentoAsync(a, ct).ConfigureAwait(false); // virou convênio: a conta prevista do particular sai; virou particular: entra
                }
            }

            a.MarcarPrioridade(conferencia.Prioridade);
            _ = Paciente.Telefone(conferencia.Telefone, "telefone");
            if (a.ConvenioId is not null && !string.IsNullOrWhiteSpace(conferencia.NumeroDaCarteirinha) && conferencia.NumeroDaCarteirinha.Trim().Length > 20)
            {
                throw new RegraVioladaException("O número da carteirinha tem até 20 caracteres (TISS).", "numero");
            }

            var paciente = await ObterAsync(Dados.Consultar<Contraparte>().Where(c => c.Id == a.PacienteId), "Paciente não encontrado.", null, ct).ConfigureAwait(false);
            var conferido = new List<string>();
            var telefone = string.IsNullOrWhiteSpace(conferencia.Telefone) ? null : conferencia.Telefone.Trim();
            if (telefone != paciente.Telefone && telefone is not null)
            {
                paciente.DefinirContato(paciente.Email, telefone, paciente.Endereco);
                conferido.Add("telefone atualizado");
            }

            var endereco = string.IsNullOrWhiteSpace(conferencia.Endereco) ? null : conferencia.Endereco.Trim();
            if (endereco is not null && endereco != paciente.Endereco)
            {
                paciente.DefinirContato(paciente.Email, paciente.Telefone, endereco);
                conferido.Add("endereço atualizado");
            }

            if (conferencia.TrocarConvenio)
            {
                conferido.Add(a.ConvenioId is not null ? "convênio trocado" : a.TabelaDoConvenioId is not null ? "particular pela tabela do convênio" : "passou a particular");
            }

            if (conferencia.Prioridade != CondicaoDePrioridade.Nenhuma)
            {
                conferido.Add("prioridade: " + string.Join(", ", RegrasDaFila.Todas.Where(c => conferencia.Prioridade.HasFlag(c)).Select(RegrasDaFila.Rotulo)));
            }

            if (a.ConvenioId is { } convenioId && !string.IsNullOrWhiteSpace(conferencia.NumeroDaCarteirinha))
            {
                conferido.Add(await ConferirCarteirinhaAsync(a.PacienteId, convenioId, conferencia.NumeroDaCarteirinha, conferencia.ValidadeDaCarteirinha, "na chegada", ct).ConfigureAwait(false));
            }

            a.RegistrarChegada(Hoje, Autor, Agora);
            Auditar("recepcao.chegada", nameof(Agendamento), a.Id, $"Chegada de {paciente.Nome} às {Agora:HH\\:mm}" + (conferido.Count > 0 ? $" ({string.Join(", ", conferido)})" : string.Empty));
            // Pacote (dono, 25/11/2026): quando o profissional não usa o sistema (ex.: fisioterapia), ninguém vai finalizar o
            // atendimento: a sessão sai na chegada. Com médico no sistema, sai no finalizar (ou no "atendido" da recepção).
            if (a.ConvenioId is null && !await ProfissionalUsaOSistemaAsync(a.ProfissionalId, ct).ConfigureAwait(false))
            {
                await BaixarSessaoDoPacoteAsync(a, ct).ConfigureAwait(false);
            }

            // Conferência do primeiro uso (26/11/2026): marcado ANTES de existir preço, a conta prevista não nasceu e o "Cobrar" ficava sem
            // valor. Na chegada, o particular sem conta (e sem pacote que cubra) ganha a conta prevista pelo preço vigente, com a trilha.
            if (a.ConvenioId is null && await CDML.Aplicacao.Financeiro.Particular.PacoteQueCobre.DoAtendimentoAsync(Dados, a, Hoje, ct).ConfigureAwait(false) is null)
            {
                await ContaDoAgendamento.LancarPrevistaSemSalvarAsync(Dados, a, Autor, Agora, Trilha, ct, "na chegada, pelo preço vigente da tabela").ConfigureAwait(false);
            }

            await Dados.SalvarAsync(ct).ConfigureAwait(false);
        }, ct);

    /// <summary>O profissional usa o sistema quando a agenda dele está ligada a um usuário (é ele quem finaliza o atendimento).</summary>
    private Task<bool> ProfissionalUsaOSistemaAsync(Guid profissionalId, CancellationToken ct) =>
        Dados.ExisteAsync(Dados.Ler<AgendaDoProfissional>().Where(g => g.Id == profissionalId && g.UsuarioId != null), ct);

    public Task<Resultado> IniciarAtendimentoAsync(Guid agendamentoId, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDaRecepcao.RegistrarChegada, async () =>
        {
            var a = await AgendamentoAsync(agendamentoId, ct).ConfigureAwait(false);
            a.IniciarAtendimento(Agora);
            Auditar("recepcao.em-atendimento", nameof(Agendamento), a.Id, $"Atendimento iniciado às {Agora:HH\\:mm}");
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
        }, ct);

    public Task<Resultado<AtendimentoConcluido>> MarcarAtendidoAsync(Guid agendamentoId, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDaRecepcao.RegistrarChegada, () => ConcluirAsync(agendamentoId, primeiraVez: true, ct), ct);

    public Task<Resultado<AtendimentoConcluido>> CriarGuiaPendenteAsync(Guid agendamentoId, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDoFaturamento.Lancar, () => ConcluirAsync(agendamentoId, primeiraVez: false, ct), ct);

    public Task<Resultado> RegistrarFaltaAsync(Guid agendamentoId, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDaRecepcao.RegistrarChegada, async () =>
        {
            var a = await AgendamentoAsync(agendamentoId, ct).ConfigureAwait(false);
            a.RegistrarFalta(Autor, Agora, AgoraNaClinica);
            Auditar("recepcao.falta", nameof(Agendamento), a.Id, $"Falta registrada no horário de {a.Data:dd/MM/yyyy} às {a.Inicio:HH\\:mm}");
            await AlinharContaDoAtendimentoAsync(a, ct).ConfigureAwait(false);
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
        }, ct);

    public Task<Resultado<DeclaracaoDeComparecimento>> EmitirDeclaracaoAsync(Guid agendamentoId, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDaRecepcao.RegistrarChegada, async () =>
        {
            var a = await ObterAsync(Dados.Ler<Agendamento>().Where(x => x.Id == agendamentoId), "Agendamento não encontrado.", null, ct).ConfigureAwait(false);
            if (a.ChegouEm is null)
            {
                throw new RegraVioladaException("A declaração de comparecimento é de quem veio: registre a chegada primeiro.", "situacao");
            }

            var c = await ObterAsync(Dados.Ler<Contraparte>().Where(x => x.Id == a.PacienteId), "Paciente não encontrado.", null, ct).ConfigureAwait(false);
            var f = await Dados.PrimeiroAsync(Dados.Ler<Paciente>().Where(x => x.Id == a.PacienteId), ct).ConfigureAwait(false);
            var config = await ConfiguracaoAsync(ct).ConfigureAwait(false);
            var agora = Agora;

            // A mesma regra do consultório (uma regra, um lugar): chegada; saída registrada ou a hora do atendido; sem as duas, nula.
            var declaracao = CDML.Aplicacao.Consultorio.RegrasDaDeclaracao.Montar(a, Paciente.NomeParaChamar(c.Nome, f?.NomeSocial), f?.DataDeNascimento, config,
                Autor.Nome, agora);
            var codigo = declaracao.Codigo;
            Dados.Adicionar(DeclaracaoEmitida.Registrar(a, codigo, Autor, agora));
            Auditar("recepcao.declaracao", nameof(Agendamento), a.Id, $"Declaração de comparecimento {codigo} emitida para {c.Nome}");
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
            return declaracao;
        }, ct);

    /// <summary>
    /// Marca atendido (primeira vez) ou só tenta de novo a guia pendente (faturamento) e, no convênio, cria o rascunho da guia no
    /// mesmo salvamento. A regra do faturamento que recusa o rascunho vira "guia pendente" com a frase dela; número de guia
    /// repetido (outra guia no mesmo instante) tenta de novo; se ainda assim não grava, o atendimento é gravado sozinho, pendente.
    /// </summary>
    private async Task<AtendimentoConcluido> ConcluirAsync(Guid agendamentoId, bool primeiraVez, CancellationToken ct)
    {
        for (var tentativa = 1; ; tentativa++)
        {
            var a = await AgendamentoAsync(agendamentoId, ct).ConfigureAwait(false);
            if (primeiraVez)
            {
                a.MarcarAtendido(Autor, Agora);
                Auditar("recepcao.atendido", nameof(Agendamento), a.Id, $"Atendido às {Agora:HH\\:mm}");
                await RepasseDaTroca.AbaterAsDevolucoesAnterioresAsync(Dados, a, Hoje, Autor, Agora, ct).ConfigureAwait(false);
                if (a.ConvenioId is null) await BaixarSessaoDoPacoteAsync(a, ct).ConfigureAwait(false); // idempotente: a da chegada não sai de novo
                await RetornoDoAtendimento.GerarSemSalvarAsync(Dados, a, Autor, Agora, ct).ConfigureAwait(false);
            }
            else if (a.Guia != GuiaDoAtendimento.Pendente)
            {
                throw new RegraVioladaException(a.Guia == GuiaDoAtendimento.Enviada
                    ? "A guia deste atendimento já foi criada: abra em Guias."
                    : "Este atendimento não tem guia pendente.", "guia");
            }

            if (a.ConvenioId is null)
            {
                await Dados.SalvarAsync(ct).ConfigureAwait(false);
                return new AtendimentoConcluido(a.Guia, null);
            }

            try
            {
                var dadosDaGuia = await DadosDaGuiaAsync(a, ct).ConfigureAwait(false);
                var guia = await ServicoDeGuias.AdicionarRascunhoAsync(Dados, dadosDaGuia, Autor, Agora,
                    $"pela recepção, do atendimento de {a.Data:dd/MM/yyyy} às {a.Inicio:HH\\:mm}", ct).ConfigureAwait(false);
                a.RegistrarGuia(guia.Id);
                Auditar("recepcao.guia-enviada", nameof(Agendamento), a.Id, $"Rascunho da guia {guia.Numero} enviado ao faturamento");
            }
            catch (RegraVioladaException e)
            {
                // A regra do faturamento recusou o rascunho (convênio pausado, falta procedimento…): nada da guia foi acrescentado.
                a.MarcarGuiaPendente(e.Message);
                Auditar("recepcao.guia-pendente", nameof(Agendamento), a.Id, "Guia pendente para o faturamento", e.Message);
            }

            try
            {
                await Dados.SalvarAsync(ct).ConfigureAwait(false);
                return new AtendimentoConcluido(a.Guia, a.MotivoDaGuiaPendente);
            }
            catch (RegistroRepetidoException) when (tentativa < Tentativas)
            {
                // Outra guia pegou o mesmo número no mesmo instante: refaz desde a leitura.
                Dados.Descartar();
            }
            catch (RegistroRepetidoException)
            {
                // Compensação: o atendimento não some. Grava só ele, com a guia pendente, para o faturamento.
                Dados.Descartar();
                var sozinho = await AgendamentoAsync(agendamentoId, ct).ConfigureAwait(false);
                if (primeiraVez)
                {
                    sozinho.MarcarAtendido(Autor, Agora);
                    Auditar("recepcao.atendido", nameof(Agendamento), sozinho.Id, $"Atendido às {Agora:HH\\:mm}");
                    await RepasseDaTroca.AbaterAsDevolucoesAnterioresAsync(Dados, sozinho, Hoje, Autor, Agora, ct).ConfigureAwait(false);
                    await RetornoDoAtendimento.GerarSemSalvarAsync(Dados, sozinho, Autor, Agora, ct).ConfigureAwait(false);
                }

                const string motivo = "O número da guia não pôde ser reservado agora (muitas guias ao mesmo tempo). Crie a guia de novo.";
                sozinho.MarcarGuiaPendente(motivo);
                Auditar("recepcao.guia-pendente", nameof(Agendamento), sozinho.Id, "Guia pendente para o faturamento", motivo);
                await Dados.SalvarAsync(ct).ConfigureAwait(false);
                return new AtendimentoConcluido(sozinho.Guia, sozinho.MotivoDaGuiaPendente);
            }
        }
    }

    /// <summary>
    /// O que o sistema sabe para o rascunho (regra de UX 3): paciente, convênio, carteirinha do dia, profissional (como vai na
    /// guia), data e tipo. O procedimento é o do agendamento ou, na consulta e no retorno, o da agenda do profissional; exame
    /// sem código fica pendente (o faturamento escolhe).
    /// </summary>
    private async Task<DadosDaGuia> DadosDaGuiaAsync(Agendamento a, CancellationToken ct)
    {
        var convenioId = a.ConvenioId!.Value;
        var profissional = await Dados.PrimeiroAsync(Dados.Ler<ProfissionalDaClinica>().Where(p => p.Id == a.ProfissionalId), ct).ConfigureAwait(false)
            ?? throw new RegraVioladaException("O profissional do atendimento não foi encontrado no cadastro.", "profissional");
        var agenda = await Dados.PrimeiroAsync(Dados.Ler<AgendaDoProfissional>().Where(x => x.Id == a.ProfissionalId), ct).ConfigureAwait(false);
        var codigo = a.CodigoDoProcedimento ?? (Agendamento.EhConsulta(a.Tipo) ? agenda?.ProcedimentoDaConsulta : null);
        if (codigo is null)
        {
            throw new RegraVioladaException(!Agendamento.EhConsulta(a.Tipo)
                ? $"{(a.Tipo == TipoDeAgendamento.Sessao ? "A sessão" : "O exame")} foi marcad{(a.Tipo == TipoDeAgendamento.Sessao ? "a" : "o")} sem o código do procedimento: o faturamento escolhe o procedimento ao criar a guia."
                : $"A consulta de {profissional.Nome} não tem o código do procedimento: informe o código no tipo de atendimento (Serviços e preços), ou crie a guia à mão.", "procedimento");
        }

        var nome = await Dados.PrimeiroAsync(Dados.Ler<Contraparte>().Where(c => c.Id == a.PacienteId).Select(c => c.Nome), ct).ConfigureAwait(false) ?? string.Empty;
        var carteirinhas = (await CarteirinhasAsync([a.PacienteId], ct).ConfigureAwait(false)).Select(c => c.ParaAviso());
        var carteirinha = RegrasDaAgenda.CarteirinhaDoDia(convenioId, carteirinhas, a.Data);
        var consulta = Agendamento.EhConsulta(a.Tipo);

        // A autorização prévia que a recepção registrou vai na guia (um dado, um lugar): só a autorizada, do mesmo convênio, válida no dia.
        var registro = await Dados.PrimeiroAsync(Dados.Ler<AutorizacaoDoAgendamento>().Where(r => r.AgendamentoId == a.Id), ct).ConfigureAwait(false);
        var autorizacao = RegrasDaAutorizacaoPrevia.ParaAGuia(registro, a.ConvenioId, a.Data);
        return new DadosDaGuia(
            consulta ? TipoDeGuia.Consulta : TipoDeGuia.SpSadt,
            convenioId,
            a.PacienteId,
            nome,
            carteirinha?.Numero,
            carteirinha?.Validade,
            a.Data,
            profissional.ParaGuia(),
            autorizacao?.Senha,
            autorizacao?.ValidadeDaSenha,
            [(codigo, null, 1)],
            null,
            consulta ? (a.Tipo == TipoDeAgendamento.Retorno ? TipoDeConsulta.Retorno : TipoDeConsulta.Primeira) : null,
            consulta ? null : TipoDeAtendimento.Exame,
            autorizacao?.DataDaAutorizacao);
    }

    private Task<Agendamento> AgendamentoAsync(Guid id, CancellationToken ct) =>
        ObterAsync(Dados.Consultar<Agendamento>().Where(a => a.Id == id), "Agendamento não encontrado: recarregue a tela.", null, ct);
}
