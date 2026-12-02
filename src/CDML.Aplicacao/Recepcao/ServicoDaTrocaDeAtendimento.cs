using CDML.Aplicacao.Financeiro;
using CDML.Aplicacao.Financeiro.Dados;
using CDML.Aplicacao.Financeiro.Particular;
using CDML.Aplicacao.Portas;
using CDML.Dominio;
using CDML.Dominio.Cadastros;
using CDML.Dominio.Faturamento;
using CDML.Dominio.Financeiro;
using CDML.Dominio.Recepcao;

namespace CDML.Aplicacao.Recepcao;

/// <summary>
/// v100 (cliente, 01/12/2026): trocar o atendimento já marcado ("marcou com preventivo e é sem") e ajustar só o valor. A regra
/// do dinheiro, num lugar só (<see cref="AcertarAsync"/>), nunca trava o médico e nunca move dinheiro sozinha:
/// <list type="bullet">
/// <item>sem pagamento: a conta prevista vai ao valor novo (o ajuste gravado e a trilha);</item>
/// <item>paga e o novo é maior: a conta cresce e a diferença fica a receber (a recepção cobra, como hoje);</item>
/// <item>paga e o novo é menor: a conta desce até o que foi pago e a tela mostra "Devolver R$ Z": a recepção registra a
///   devolução pelo fluxo que já existe;</item>
/// <item>convênio: não há conta no balcão; com a guia já criada, a troca não se faz aqui (a guia já levou o atendimento).</item>
/// </list>
/// O repasse e o RDO leem o tipo do agendamento na hora: depois da troca, seguem o tipo novo sem passo a mais. Por isso a troca
/// não se faz em mês fechado (o RDO e o repasse dele já foram conferidos): reabre-se o mês no Financeiro.
/// </summary>
public sealed partial class ServicoDaTrocaDeAtendimento(IDadosDoFinanceiro dados, IUsuarioAtual usuario, IRelogio relogio, ICalendarioDeDiasUteis calendario)
    : BaseDaRecepcao(dados, usuario, relogio, calendario), IServicoDaTrocaDeAtendimento
{
    public const string OrigemDaTroca = "Troca de atendimento";
    public const string OrigemDoAjuste = "Ajuste de valor";

    public async Task<TrocaNaTela?> PrepararAsync(Guid agendamentoId, CancellationToken ct = default)
    {
        ExigirLeitura(PermissoesDaRecepcao.Agendar);
        if (await Dados.PrimeiroAsync(Dados.Ler<Agendamento>().Where(x => x.Id == agendamentoId), ct).ConfigureAwait(false) is not { } a) return null;
        var paciente = await Dados.PrimeiroAsync(Dados.Ler<Contraparte>().Where(c => c.Id == a.PacienteId).Select(c => c.Nome), ct).ConfigureAwait(false) ?? "Paciente";
        var profissional = await ContaDoAgendamento.NomeDoProfissionalAsync(Dados, a.ProfissionalId, ct).ConfigureAwait(false);
        var tipos = await Dados.ListarAsync(Dados.Ler<TipoDeAtendimentoDaAgenda>().Where(t => t.Ativo), ct).ConfigureAwait(false);
        var naturezas = tipos.Select(t => t.Natureza).Distinct().ToList();
        var precos = await Dados.ListarAsync(Dados.Ler<PrecoDoParticular>().Where(p => naturezas.Contains(p.Tipo)), ct).ConfigureAwait(false);
        var opcoes = new List<OpcaoDeTroca>();
        foreach (var t in tipos.Where(t => t.Id != a.TipoDeAtendimentoId && !t.ForaDoSistema).OrderBy(t => t.Nome, StringComparer.Create(PtBr, true)))
        {
            var preco = await ContaDoAgendamento.PrecoPeloCatalogoAsync(Dados, precos.Where(p => p.Tipo == t.Natureza).ToList(), t.Natureza, t.CodigoDoProcedimento,
                a.ProfissionalId, a.Data, t.Id, a.ConvenioId ?? a.TabelaDoConvenioId, ct).ConfigureAwait(false);
            opcoes.Add(new OpcaoDeTroca(t.Id, t.Nome, t.Natureza, t.DuracaoEmMinutos, preco?.Valor));
        }

        var titulo = await TituloAsync(a.Id, rastrear: false, ct).ConfigureAwait(false);
        var atual = tipos.FirstOrDefault(t => t.Id == a.TipoDeAtendimentoId)?.Nome
            ?? await Dados.PrimeiroAsync(Dados.Ler<TipoDeAtendimentoDaAgenda>().Where(t => t.Id == a.TipoDeAtendimentoId).Select(t => t.Nome), ct).ConfigureAwait(false)
            ?? Agendamento.Rotulo(a.Tipo);
        var valorAtual = titulo?.ValorTotal ?? (a.ConvenioId is null ? await ValorDaTabelaAsync(a, ct).ConfigureAwait(false) : null);
        return new TrocaNaTela(a.Id, paciente, profissional, a.Data, a.Inicio, a.SemHorario, a.TipoDeAtendimentoId, atual, a.ConvenioId is not null, valorAtual,
            titulo?.Parcelas.Sum(p => p.ValorBaixado) ?? 0m, await BloqueioDaTrocaAsync(a, ct).ConfigureAwait(false), await BloqueioDoAjusteAsync(a, titulo, ct).ConfigureAwait(false),
            opcoes);
    }

    public Task<Resultado<PreviaDaTroca>> PreverTrocaAsync(Guid agendamentoId, Guid tipoId, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDaRecepcao.Agendar, () => TrocaAsync(agendamentoId, tipoId, gravar: false, ct), ct);

    public Task<Resultado<PreviaDaTroca>> TrocarAsync(Guid agendamentoId, Guid tipoId, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDaRecepcao.Agendar, () => TrocaAsync(agendamentoId, tipoId, gravar: true, ct), ct);

    public Task<Resultado<PreviaDaTroca>> PreverAjusteAsync(Guid agendamentoId, decimal valor, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDaRecepcao.AjustarValorDoAtendimento, () => AjusteAsync(agendamentoId, valor, null, gravar: false, ct), ct);

    public Task<Resultado<PreviaDaTroca>> AjustarValorAsync(Guid agendamentoId, decimal valor, MotivoDoAjusteDeValor motivo, string? detalhe, CancellationToken ct = default) =>
        ExecutarAsync(PermissoesDaRecepcao.AjustarValorDoAtendimento, () => AjusteAsync(agendamentoId, valor, Motivo(motivo, detalhe), gravar: true, ct), ct);

    // ───────────── Troca ─────────────

    private async Task<PreviaDaTroca> TrocaAsync(Guid agendamentoId, Guid tipoId, bool gravar, CancellationToken ct)
    {
        // A prévia não mexe no agendamento (na prévia das telas, a leitura devolve o próprio objeto da memória): o valor novo e o
        // horário saem do tipo escolhido; só o ato troca e grava.
        var consulta = gravar ? Dados.Consultar<Agendamento>() : Dados.Ler<Agendamento>();
        var a = await ObterAsync(consulta.Where(x => x.Id == agendamentoId), "Agendamento não encontrado: recarregue a tela.", null, ct).ConfigureAwait(false);
        var tipo = await ObterAsync(Dados.Ler<TipoDeAtendimentoDaAgenda>().Where(t => t.Id == tipoId && t.Ativo), "Escolha um atendimento ativo da lista.", "tipo", ct)
            .ConfigureAwait(false);
        if (await BloqueioDaTrocaAsync(a, ct).ConfigureAwait(false) is { } bloqueio) throw new RegraVioladaException(bloqueio, "situacao");
        if (tipo.Id == a.TipoDeAtendimentoId) throw new RegraVioladaException("É o mesmo atendimento de agora: escolha outro.", "tipo");
        if (tipo.ForaDoSistema) throw new RegraVioladaException(TipoDeAtendimentoDaAgenda.FraseForaDoSistema(tipo.Nome), "tipo");

        var antes = await DescreverAsync(a, ct).ConfigureAwait(false);
        var duracao = a.SemHorario ? a.DuracaoEmMinutos : tipo.DuracaoEmMinutos;
        var aviso = await AvisoDoHorarioAsync(a, duracao, ct).ConfigureAwait(false);
        var precoAntes = await PrecoDoCatalogoAsync(a, a.Tipo, a.CodigoDoProcedimento, a.TipoDeAtendimentoId, ct).ConfigureAwait(false);
        var precoNovo = await PrecoDoCatalogoAsync(a, tipo.Natureza, tipo.CodigoDoProcedimento, tipo.Id, ct).ConfigureAwait(false);

        PreviaDaTroca previa;
        if (a.ConvenioId is not null)
        {
            if (gravar) a.TrocarTipoDeAtendimento(tipo.Id, tipo.Natureza, tipo.CodigoDoProcedimento, duracao);
            previa = new PreviaDaTroca(antes, tipo.Nome, precoAntes?.Valor, precoNovo?.Valor, 0m, 0m, 0m, true, null, aviso);
        }
        else
        {
            var titulo = await TituloAsync(a.Id, gravar, ct).ConfigureAwait(false);
            if (precoNovo is null && titulo is not null && titulo.Parcelas.Sum(p => p.ValorBaixado) > 0)
            {
                throw new RegraVioladaException($"\"{tipo.Nome}\" não tem preço em Serviços e preços: cadastre o preço antes de trocar um atendimento já pago.", "tipo");
            }

            var valorAntes = precoAntes is null ? null : await ContaDoAgendamento.ValorDaTabelaAsync(Dados, a, precoAntes, ct).ConfigureAwait(false);
            var novo = precoNovo is null ? null : await ContaDoAgendamento.ValorDaTabelaAsync(Dados, a, precoNovo, ct).ConfigureAwait(false);
            // O pacote confere o tipo NOVO (antes de gravar, sem mexer no agendamento): a prévia já diz se ele cobre ou não.
            var pacote = new Pacotes((await PacoteQueCobre.DoAtendimentoAsync(Dados, a, Hoje, ct).ConfigureAwait(false))?.Nome,
                await PacoteDoTipoAsync(a, tipo.Natureza, tipo.CodigoDoProcedimento, ct).ConfigureAwait(false));
            var pedeOGerente = PedeOGerente(a, titulo, valorAntes, novo);
            if (gravar && pedeOGerente is not null) throw new RegraVioladaException(pedeOGerente, "tipo");
            var avisoDoRepasse = await RepasseFechadoAsync(a, antes, tipo, gravar, ct).ConfigureAwait(false);
            if (gravar) a.TrocarTipoDeAtendimento(tipo.Id, tipo.Natureza, tipo.CodigoDoProcedimento, duracao);
            previa = await AcertarAsync(a, titulo, novo, $"{OrigemDaTroca}: de {antes} para {tipo.Nome}", OrigemDaTroca, gravar, ct, pacote).ConfigureAwait(false);
            previa = previa with
            {
                De = antes, Para = tipo.Nome, ValorDe = previa.ValorDe ?? valorAntes, AvisoDoHorario = aviso, AvisoDoRepasse = avisoDoRepasse, PedeOGerente = pedeOGerente,
            };
        }

        if (gravar)
        {
            Auditar("agenda.atendimento-trocado", nameof(Agendamento), a.Id,
                $"Atendimento de {a.Data:dd/MM/yyyy} às {a.Inicio:HH\\:mm} trocado de {antes} para {tipo.Nome}" + FraseDoDinheiro(previa), null);
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
        }

        return previa;
    }

    // ───────────── Ajuste de valor ─────────────

    private async Task<PreviaDaTroca> AjusteAsync(Guid agendamentoId, decimal valor, string? motivo, bool gravar, CancellationToken ct)
    {
        if (valor < 0 || !CDML.Dominio.Financeiro.Dinheiro.TemDuasCasas(valor))
        {
            throw new RegraVioladaException("O valor fica em zero ou mais, com duas casas (zero é cortesia).", "valor");
        }

        var a = await ObterAsync(Dados.Ler<Agendamento>().Where(x => x.Id == agendamentoId), "Agendamento não encontrado: recarregue a tela.", null, ct).ConfigureAwait(false);
        var titulo = await TituloAsync(a.Id, gravar, ct).ConfigureAwait(false);
        if (await BloqueioDoAjusteAsync(a, titulo, ct).ConfigureAwait(false) is { } bloqueio) throw new RegraVioladaException(bloqueio, "valor");
        var antes = await DescreverAsync(a, ct).ConfigureAwait(false);
        PreviaDaTroca previa;
        if (titulo is null)
        {
            // Particular sem conta (marcado antes do preço, ou sem preço na tabela): o ajuste cria a conta com o valor combinado.
            // Com preço na tabela, a conta nasce pela tabela e desce (ou sobe) ao valor com o ajuste "Ajuste de valor": a chegada, a
            // remarcação e o balcão reconhecem o combinado e não o refazem pela tabela. Sem preço, nasce direto no valor combinado.
            var daTabela = await ValorDaTabelaAsync(a, ct).ConfigureAwait(false);
            if (gravar && (valor > 0 || daTabela > 0))
            {
                titulo = await ContaDoAgendamento.LancarPrevistaSemSalvarAsync(Dados, a, Autor, Agora, Trilha, ct, "no ajuste de valor", daTabela > 0 ? null : valor)
                    .ConfigureAwait(false);
                if (titulo is null && valor > 0)
                {
                    throw new RegraVioladaException("Não deu para criar a conta deste atendimento (o balcão ainda não foi configurado, ou o mês está fechado): "
                        + "cobre o valor ao receber no balcão.", "valor");
                }

                if (titulo is not null && titulo.ValorTotal != valor)
                {
                    var diferenca = Math.Abs(titulo.ValorTotal - valor);
                    Dados.Adicionar(titulo.ValorTotal > valor
                        ? titulo.AbaterDoValor(diferenca, Hoje, titulo.Competencia, OrigemDoAjuste, a.Id, motivo ?? OrigemDoAjuste, Autor, Agora)
                        : titulo.DevolverAoValor(diferenca, Hoje, titulo.Competencia, OrigemDoAjuste, a.Id, motivo ?? OrigemDoAjuste, Autor, Agora));
                }
            }

            previa = new PreviaDaTroca(string.Empty, string.Empty, daTabela, valor, 0m, valor, 0m, false, valor == 0 ? "Cortesia: nada a cobrar." : null, null);
        }
        else
        {
            previa = await AcertarAsync(a, titulo, valor, motivo ?? OrigemDoAjuste, OrigemDoAjuste, gravar, ct).ConfigureAwait(false);
        }

        if (gravar)
        {
            Auditar("titulo.valor-ajustado", titulo is null ? nameof(Agendamento) : nameof(Titulo), titulo?.Id ?? a.Id,
                $"Valor do atendimento ({antes}, {a.Data:dd/MM/yyyy}) ajustado" + FraseDoDinheiro(previa), motivo);
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
        }

        return previa with { De = antes, Para = antes };
    }

    private static string Motivo(MotivoDoAjusteDeValor motivo, string? detalhe)
    {
        var d = string.IsNullOrWhiteSpace(detalhe) ? null : detalhe.Trim();
        if (motivo == MotivoDoAjusteDeValor.Outro && d is null) throw new RegraVioladaException("Diga o motivo do ajuste.", "detalhe");
        var nome = motivo switch
        {
            MotivoDoAjusteDeValor.Desconto => "Desconto",
            MotivoDoAjusteDeValor.Cortesia => "Cortesia",
            MotivoDoAjusteDeValor.ErroDeCadastro => "Erro de cadastro",
            MotivoDoAjusteDeValor.Outro => "Outro",
            _ => throw new RegraVioladaException("Escolha o motivo: desconto, cortesia, erro de cadastro ou outro.", "motivo"),
        };
        var texto = d is null ? nome : $"{nome}: {d}";
        return texto.Length > AjusteDeValorDoTitulo.MaximoDoMotivo ? throw new RegraVioladaException("O motivo passa de 500 caracteres: resuma.", "detalhe") : texto;
    }

    // ───────────── O dinheiro, num lugar só ─────────────

    /// <summary>
    /// Leva a conta do atendimento particular ao valor <paramref name="novo"/> (nulo: o tipo novo não tem preço). Grava só com
    /// <paramref name="gravar"/>; a conta que muda leva o ajuste (com o motivo) e a trilha. Devolve o que a tela mostra.
    /// </summary>
    /// <param name="pacote">Na troca: o pacote que cobre hoje e o que cobre o tipo novo (nulo no ajuste: o pacote é o de sempre).</param>
    private async Task<PreviaDaTroca> AcertarAsync(Agendamento a, Titulo? titulo, decimal? novo, string motivo, string origem, bool gravar, CancellationToken ct,
        Pacotes? pacote = null)
    {
        pacote ??= new Pacotes(null, (await PacoteQueCobre.DoAtendimentoAsync(Dados, a, Hoje, ct).ConfigureAwait(false))?.Nome);
        var naoCobre = pacote.Antes is { } antes && pacote.Novo is null ? $"O pacote {antes} não cobre o atendimento novo: passa a ser cobrado." : null;
        if (titulo is null)
        {
            // Sem conta: a regra de sempre (marcado: a conta prevista acompanha o agendamento; já chegou: entra pelo preço vigente).
            if (gravar)
            {
                if (a.Aberto) await AlinharContaDoAtendimentoAsync(a, ct).ConfigureAwait(false);
                else if (pacote.Novo is null) await ContaDoAgendamento.LancarPrevistaSemSalvarAsync(Dados, a, Autor, Agora, Trilha, ct, "na troca do atendimento").ConfigureAwait(false);
            }

            var cobertura = pacote.Novo is { } nome ? $"Coberto pelo pacote {nome}."
                : novo is null ? "Sem preço em Serviços e preços: o valor se combina no balcão." : naoCobre;
            return new PreviaDaTroca(string.Empty, string.Empty, null, pacote.Novo is null ? novo : null, 0m, pacote.Novo is null ? novo ?? 0m : 0m, 0m, false, cobertura, null);
        }

        var total = titulo.ValorTotal;
        var pago = titulo.Parcelas.Sum(p => p.ValorBaixado);
        if (pago == 0m && (novo is null || pacote.Novo is not null))
        {
            // Sem preço, ou o pacote cobre o tipo novo, e nada pago: a conta sai, com o motivo; o balcão cobra o que houver a cobrar.
            var porque = pacote.Novo is { } coberto ? $"Coberto pelo pacote {coberto}" : motivo;
            if (gravar)
            {
                titulo.Cancelar(porque, Autor, Agora);
                titulo.LiberarChaveDeOrigem();
                Auditar("titulo.cancelado", nameof(Titulo), titulo.Id, $"Conta a receber do atendimento cancelada: {titulo.Descricao}", porque);
            }

            return new PreviaDaTroca(string.Empty, string.Empty, total, null, 0m, 0m, 0m, false,
                pacote.Novo is not null ? $"{porque}: a conta sai." : "Sem preço em Serviços e preços: a conta sai e o valor se combina no balcão.", null);
        }

        if (novo is null) throw new RegraVioladaException("O atendimento novo não tem preço em Serviços e preços: cadastre o preço antes de trocar um atendimento já pago.", "tipo");
        if (novo.Value != total && titulo.Parcelas.Count != 1)
        {
            throw new RegraVioladaException("Esta conta foi parcelada pelo financeiro: o valor se ajusta em Financeiro › Contas a receber.", "valor");
        }

        if (gravar && novo.Value != total)
        {
            var competencia = await MesFechadoAsync(titulo.Competencia, ct).ConfigureAwait(false) ? Hoje : titulo.Competencia;
            if (novo.Value > total)
            {
                Dados.Adicionar(titulo.DevolverAoValor(novo.Value - total, Hoje, competencia, origem, a.Id, motivo, Autor, Agora));
            }
            else if (Math.Min(total - novo.Value, total - pago) is var corte && corte > 0)
            {
                Dados.Adicionar(titulo.AbaterDoValor(corte, Hoje, competencia, origem, a.Id, motivo, Autor, Agora));
            }

            if (origem == OrigemDaTroca)
            {
                titulo.DefinirDescricao(ContaDoAgendamento.Referente(a, await ContaDoAgendamento.PrecoAsync(Dados, a, ct).ConfigureAwait(false),
                    await ContaDoAgendamento.NomeDoProfissionalAsync(Dados, a.ProfissionalId, ct).ConfigureAwait(false)), titulo.Documento);
            }

            Auditar("titulo.valor", nameof(Titulo), titulo.Id, $"Conta a receber do atendimento: de {Moeda(total)} para {Moeda(titulo.ValorTotal)}", motivo);
        }

        // Cortesia (zero, nada pago): a conta fica, em zero, para a chegada e a remarcação não a refazerem pelo preço da tabela.
        return new PreviaDaTroca(string.Empty, string.Empty, total, novo, pago, Math.Max(0m, novo.Value - pago), Math.Max(0m, pago - novo.Value), false,
            novo == 0m && pago == 0m ? "Cortesia: nada a cobrar." : naoCobre, null);
    }

    /// <summary>O pacote que cobre o atendimento hoje e o que cobriria com o tipo escolhido.</summary>
    private sealed record Pacotes(string? Antes, string? Novo);

    /// <summary>
    /// O pacote que cobriria o atendimento com o tipo escolhido, sem mexer no agendamento: a sessão já baixada segue coberta; o
    /// atendimento já pago avulso não é coberto (a regra de <see cref="PacoteQueCobre"/>); senão, o pacote ativo que cobre o tipo.
    /// </summary>
    private async Task<string?> PacoteDoTipoAsync(Agendamento a, TipoDeAgendamento natureza, string? codigo, CancellationToken ct)
    {
        if (a.ConvenioId is not null) return null;
        if (await PacoteQueCobre.DoAtendimentoAsync(Dados, a, Hoje, ct).ConfigureAwait(false) is { SessaoJaBaixada: true } baixada) return baixada.Nome;
        if (await Dados.ExisteAsync(Dados.Ler<RecebimentoNoBalcao>().Where(r => r.AgendamentoId == a.Id && r.EstornadoEm == null), ct).ConfigureAwait(false)) return null;
        return (await PacoteQueCobre.ParaMarcarAsync(Dados, a.PacienteId, natureza, codigo, a.Data > Hoje ? a.Data : Hoje, ct).ConfigureAwait(false))?.Nome;
    }

    private static string FraseDoDinheiro(PreviaDaTroca p) =>
        (p.Convenio ? " (convênio: sem conta no balcão)" : p.ValorDe != p.ValorPara ? $"; valor de {Valor(p.ValorDe)} para {Valor(p.ValorPara)}" : "; valor sem mudança")
        + (p.AReceber > 0 && p.Pago > 0 ? $"; a receber {Moeda(p.AReceber)}" : string.Empty)
        + (p.ADevolver > 0 ? $"; devolver {Moeda(p.ADevolver)} ao paciente" : string.Empty);

    private static string Valor(decimal? v) => v is { } x ? Moeda(x) : "sem preço";

    // ───────────── Apoio ─────────────

    private async Task<string?> BloqueioDaTrocaAsync(Agendamento a, CancellationToken ct) =>
        a.Situacao is SituacaoDoAgendamento.Cancelado or SituacaoDoAgendamento.Faltou ? "Horário cancelado ou com falta: não troca de atendimento."
        : a.ConvenioId is not null && a.GuiaId is not null ? Agendamento.FraseDaGuiaCriada
        : await MesFechadoAsync(a.Data, ct).ConfigureAwait(false) ? FraseDoMesFechado(a.Data)
        : null;

    /// <summary>A troca muda o tipo, e o RDO e o repasse do mês leem o tipo: mês fechado não se reescreve daqui.</summary>
    public static string FraseDoMesFechado(DateOnly data) =>
        $"O mês de {data:MM/yyyy} já está fechado no Financeiro: para trocar este atendimento, peça ao financeiro para reabrir o mês em Fechamento do mês.";

    private async Task<string?> BloqueioDoAjusteAsync(Agendamento a, Titulo? titulo, CancellationToken ct) =>
        !Usuario.Pode(PermissoesDaRecepcao.AjustarValorDoAtendimento) ? FraseSemPermissao(PermissoesDaRecepcao.AjustarValorDoAtendimento)
        : a.Situacao is SituacaoDoAgendamento.Cancelado or SituacaoDoAgendamento.Faltou ? "Horário cancelado ou com falta: não há valor a ajustar."
        : a.ConvenioId is not null ? "Atendimento de convênio: o valor vem da guia, não do balcão."
        : titulo is null && await PacoteQueCobre.DoAtendimentoAsync(Dados, a, Hoje, ct).ConfigureAwait(false) is { } pacote
            ? $"Coberto pelo pacote {pacote.Nome}: o valor é o do pacote."
        : null;

    private Task<Titulo?> TituloAsync(Guid agendamentoId, bool rastrear, CancellationToken ct)
    {
        var chave = ServicoDoBalcao.ChaveDoAtendimento(agendamentoId);
        return Dados.PrimeiroAsync((rastrear ? Dados.Consultar<Titulo>() : Dados.Ler<Titulo>()).Where(t => t.ChaveDeOrigem == chave && t.CanceladoEm == null), ct);
    }

    private async Task<decimal?> ValorDaTabelaAsync(Agendamento a, CancellationToken ct)
    {
        var preco = await ContaDoAgendamento.PrecoAsync(Dados, a, ct).ConfigureAwait(false);
        return preco is null ? null : await ContaDoAgendamento.ValorDaTabelaAsync(Dados, a, preco, ct).ConfigureAwait(false);
    }

    /// <summary>O preço da tabela do agendamento (particular, cartão sem ANS ou convênio) para um tipo, sem mexer no agendamento.</summary>
    private async Task<PrecoDoParticular?> PrecoDoCatalogoAsync(Agendamento a, TipoDeAgendamento natureza, string? codigo, Guid? tipoId, CancellationToken ct)
    {
        var convenio = a.ConvenioId;
        var precos = await Dados.ListarAsync(convenio is null
            ? Dados.Ler<PrecoDoParticular>().Where(p => p.Tipo == natureza)
            : Dados.Ler<PrecoDoParticular>().Where(p => p.Tipo == natureza && p.ConvenioId == convenio), ct).ConfigureAwait(false);
        return await ContaDoAgendamento.PrecoPeloCatalogoAsync(Dados, precos, natureza, codigo, a.ProfissionalId, a.Data, tipoId, convenio ?? a.TabelaDoConvenioId, ct)
            .ConfigureAwait(false);
    }

    private async Task<string> DescreverAsync(Agendamento a, CancellationToken ct) =>
        a.TipoDeAtendimentoId is { } id
            ? await Dados.PrimeiroAsync(Dados.Ler<TipoDeAtendimentoDaAgenda>().Where(t => t.Id == id).Select(t => t.Nome), ct).ConfigureAwait(false) ?? Agendamento.Rotulo(a.Tipo)
            : Agendamento.Rotulo(a.Tipo);

    /// <summary>A duração nova encosta no próximo paciente do mesmo profissional: só o aviso (ninguém é movido).</summary>
    private async Task<string?> AvisoDoHorarioAsync(Agendamento a, int duracao, CancellationToken ct)
    {
        if (a.SemHorario) return null;
        var (id, prof, dia, inicio, fim) = (a.Id, a.ProfissionalId, a.Data, a.Inicio, a.Inicio.AddMinutes(duracao));
        var proximos = await Dados.ListarAsync(Dados.Ler<Agendamento>().Where(x => x.ProfissionalId == prof && x.Data == dia && x.Id != id && !x.SemHorario
            && x.Situacao != SituacaoDoAgendamento.Cancelado && x.Situacao != SituacaoDoAgendamento.Faltou && x.Inicio >= inicio)
            .Select(x => new { x.Inicio, x.PacienteId }), ct).ConfigureAwait(false);
        var proximo = proximos.Where(x => x.Inicio < fim).OrderBy(x => x.Inicio).FirstOrDefault();
        if (proximo is null) return null;
        var nome = await Dados.PrimeiroAsync(Dados.Ler<Contraparte>().Where(c => c.Id == proximo.PacienteId).Select(c => c.Nome), ct).ConfigureAwait(false) ?? "outro paciente";
        return $"Com {duracao} minutos, o atendimento vai até {fim:HH\\:mm} e passa do horário de {nome} às {proximo.Inicio:HH\\:mm}. "
            + "Ninguém foi movido: se precisar, remarque na agenda.";
    }

    private Task<bool> MesFechadoAsync(DateOnly data, CancellationToken ct) =>
        Dados.ExisteAsync(Dados.Ler<FechamentoDeMes>().Where(f => f.Ano == data.Year && f.Mes == data.Month && f.ReabertoEm == null), ct);
}
