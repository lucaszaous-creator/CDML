namespace CDML.Dominio.Cobranca;

/// <summary>Tudo o que o planejador precisa saber para decidir um dia. Nada vem do banco aqui dentro.</summary>
/// <param name="Dia">O dia da clínica que se está planejando.</param>
/// <param name="Parcelas">Parcelas em aberto (particular e convênio) com vencimento até <c>Dia + maior antecedência</c>.</param>
/// <param name="Pausas">Pausas não encerradas (ativas ou com promessa vencida ainda não avisada).</param>
/// <param name="DevedoresComRecusa">Quem pediu para não receber mensagens (opt-out registrado na régua).</param>
/// <param name="EtapasJaFeitas">Marcas parcela + etapa já planejadas em qualquer dia: nunca se repetem.</param>
/// <param name="MensagensRecentes">Mensagens ao paciente (não canceladas) dos últimos 7 dias, inclusive o próprio dia.</param>
/// <param name="EhDiaUtil">O calendário da clínica (feriados nacionais e os cadastrados).</param>
public sealed record EntradaDoPlanejador(
    DateOnly Dia,
    Regua Regua,
    IReadOnlyList<ParcelaParaCobranca> Parcelas,
    IReadOnlyList<PausaDaCobranca> Pausas,
    IReadOnlySet<Guid> DevedoresComRecusa,
    IReadOnlySet<MarcaDeEtapa> EtapasJaFeitas,
    IReadOnlyList<MensagemAoPaciente> MensagensRecentes,
    Func<DateOnly, bool> EhDiaUtil);

/// <summary>Uma parcela dentro de um envio planejado, com a etapa que a trouxe (nula no aviso de promessa vencida).</summary>
public sealed record ItemPlanejado(ParcelaParaCobranca Parcela, Guid? EtapaId, int DiasEmAtraso);

/// <summary>Um envio que o dia pede: para um devedor, por um canal, com o modelo de uma etapa.</summary>
/// <param name="Etapa">A etapa cujo modelo será usado (a mais avançada entre as parcelas agrupadas). Nula no aviso de promessa vencida.</param>
/// <param name="Destino">E-mail ou telefone do próprio devedor, conforme o canal; nulo em aviso.</param>
/// <param name="MotivoDoDesvio">Por que o canal mudou ou virou tarefa manual.</param>
/// <param name="PausaId">A promessa vencida que gerou este aviso.</param>
public sealed record EnvioPlanejado(
    Guid DevedorId,
    string NomeDoDevedor,
    OrigemDoTitulo Origem,
    CanalDeCobranca Canal,
    EtapaDaRegua? Etapa,
    string? Destino,
    string? MotivoDoDesvio,
    Guid? PausaId,
    IReadOnlyList<ItemPlanejado> Itens)
{
    public decimal Valor => Itens.Sum(i => i.Parcela.SaldoEmAberto);

    public int DiasEmAtraso => Itens.Count == 0 ? 0 : Itens.Max(i => i.DiasEmAtraso);
}

/// <summary>Parcela que tinha etapa no dia e não foi cobrada, com o motivo (para a simulação e para a equipe entender).</summary>
public sealed record ParcelaNaoCobrada(Guid ParcelaId, Guid DevedorId, string NomeDoDevedor, string Motivo);

public sealed record PlanoDoDia(DateOnly Dia, IReadOnlyList<EnvioPlanejado> Envios, IReadOnlyList<ParcelaNaoCobrada> NaoCobradas)
{
    public static PlanoDoDia Vazio(DateOnly dia) => new(dia, [], []);
}

/// <summary>
/// O coração da régua, sem banco nem relógio: dado o dia, a régua e as parcelas, quais envios são
/// devidos. As regras moram aqui, uma vez, e são testadas aqui.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Data da etapa: vencimento + dias. Se o vencimento cai em dia não útil, as etapas de depois contam a partir do próximo dia útil (o paciente pode pagar sem atraso nesse dia). Etapa que cai em dia não útil vai para o próximo dia útil.</item>
/// <item>Etapa perdida sai até <see cref="Regua.ToleranciaEmDias"/> depois; mais que isso, é pulada. Etapa de antes ou do dia do vencimento só sai até o vencimento (o texto dela diz "vence em" ou "vence hoje"). Entre várias devidas, sai só a mais avançada.</item>
/// <item>Parcela + etapa: uma vez só, nunca duas.</item>
/// <item>Várias parcelas do mesmo devedor numa mensagem; no máximo uma mensagem por devedor por dia e <see cref="Regua.MaximoPorSemana"/> em 7 dias, somando canais.</item>
/// <item>Pausa (promessa, pedido ou contestação) suspende tudo do devedor até a data; promessa vencida vira aviso à equipe.</item>
/// <item>Sem autorização, sem contato ou com pedido para parar: não fala com o paciente; vira tarefa da equipe, sem esconder.</item>
/// <item>Convênio nunca recebe mensagem: cada etapa depois do vencimento vira aviso interno para o faturamento.</item>
/// </list>
/// </remarks>
public static class PlanejadorDaRegua
{
    public static PlanoDoDia Planejar(EntradaDoPlanejador entrada)
    {
        ArgumentNullException.ThrowIfNull(entrada);
        var dia = entrada.Dia;
        var regua = entrada.Regua;
        if (!regua.Ligada || !entrada.EhDiaUtil(dia))
        {
            return PlanoDoDia.Vazio(dia);
        }

        var envios = new List<EnvioPlanejado>();
        var naoCobradas = new List<ParcelaNaoCobrada>();
        var etapas = regua.Etapas.Where(e => e.Ligada).ToList();
        var abertas = entrada.Parcelas
            .Where(p => p.Situacao == SituacaoDaParcela.EmAberto && p.SaldoEmAberto > 0)
            .ToList();

        // Promessas vencidas sem pagamento: a equipe precisa saber.
        foreach (var pausa in entrada.Pausas.Where(p => p.PromessaVencidaSemAvisoEm(dia)))
        {
            var doDevedor = abertas.Where(p => p.DevedorId == pausa.DevedorId).ToList();
            if (doDevedor.Count == 0)
            {
                continue;
            }

            envios.Add(new EnvioPlanejado(
                pausa.DevedorId,
                doDevedor[0].NomeDoDevedor,
                doDevedor[0].Origem,
                CanalDeCobranca.AvisoInterno,
                null,
                null,
                $"A promessa de pagamento até {ValoresDaMensagem.Data(pausa.Ate)} venceu e ainda há parcelas em aberto. A régua voltou a correr.",
                pausa.Id,
                doDevedor.Select(p => new ItemPlanejado(p, null, DiasEmAtraso(p, dia, entrada.EhDiaUtil))).ToList()));
        }

        foreach (var devedor in abertas.GroupBy(p => (p.DevedorId, p.Origem)))
        {
            var pausa = entrada.Pausas.Where(p => p.DevedorId == devedor.Key.DevedorId && p.AtivaEm(dia)).OrderByDescending(p => p.Ate).FirstOrDefault();
            var itens = new List<(ItemPlanejado Item, EtapaDaRegua Etapa)>();
            foreach (var parcela in devedor)
            {
                var etapa = EtapaDevida(parcela, dia, etapas, regua.ToleranciaEmDias, entrada.EtapasJaFeitas, entrada.EhDiaUtil, devedor.Key.Origem);
                if (etapa is null)
                {
                    continue;
                }

                if (pausa is not null)
                {
                    naoCobradas.Add(new ParcelaNaoCobrada(parcela.ParcelaId, parcela.DevedorId, parcela.NomeDoDevedor, DescreverPausa(pausa)));
                    continue;
                }

                itens.Add((new ItemPlanejado(parcela, etapa.Id, DiasEmAtraso(parcela, dia, entrada.EhDiaUtil)), etapa));
            }

            if (itens.Count == 0)
            {
                continue;
            }

            var principal = itens.MaxBy(i => i.Etapa.DiasEmRelacaoAoVencimento).Etapa;
            var primeira = itens[0].Item.Parcela;
            var itensDoEnvio = itens.Select(i => i.Item).OrderBy(i => i.Parcela.Vencimento).ToList();

            if (devedor.Key.Origem == OrigemDoTitulo.Convenio)
            {
                envios.Add(new EnvioPlanejado(primeira.DevedorId, primeira.NomeDoDevedor, OrigemDoTitulo.Convenio, CanalDeCobranca.AvisoInterno,
                    principal, null, "Convênio não recebe mensagem da régua: o faturamento cobra pelo canal da operadora (recurso, contato).", null, itensDoEnvio));
                continue;
            }

            var (canal, destino, motivo) = EscolherCanal(principal.Canal, primeira, entrada.DevedoresComRecusa.Contains(primeira.DevedorId));
            var limite = canal == CanalDeCobranca.AvisoInterno ? null : MotivoDoLimite(primeira.DevedorId, dia, entrada.MensagensRecentes, regua.MaximoPorSemana);
            if (limite is not null)
            {
                naoCobradas.AddRange(itensDoEnvio.Select(i => new ParcelaNaoCobrada(i.Parcela.ParcelaId, primeira.DevedorId, primeira.NomeDoDevedor, limite)));
                continue;
            }

            envios.Add(new EnvioPlanejado(primeira.DevedorId, primeira.NomeDoDevedor, OrigemDoTitulo.Particular, canal, principal, destino, motivo, null, itensDoEnvio));
        }

        return new PlanoDoDia(dia, envios, naoCobradas);
    }

    /// <summary>
    /// Nulo quando o devedor ainda pode receber mensagem no dia; senão, o motivo. Uma por dia e no
    /// máximo <paramref name="maximoPorSemana"/> em 7 dias corridos, somando canais.
    /// </summary>
    public static string? MotivoDoLimite(Guid devedorId, DateOnly dia, IReadOnlyList<MensagemAoPaciente> recentes, int maximoPorSemana)
    {
        ArgumentNullException.ThrowIfNull(recentes);
        var naJanela = recentes.Where(m => m.DevedorId == devedorId && m.Dia <= dia && m.Dia.DayNumber > dia.DayNumber - 7).ToList();
        if (naJanela.Any(m => m.Dia == dia))
        {
            return "Já recebeu uma mensagem hoje; fica para o próximo dia útil.";
        }

        return naJanela.Count >= maximoPorSemana
            ? $"Já recebeu {naJanela.Count} mensagens nos últimos 7 dias (limite da régua: {maximoPorSemana}); fica para depois."
            : null;
    }

    /// <summary>O dia em que uma etapa cai para um vencimento, já empurrado para dia útil.</summary>
    public static DateOnly DataDaEtapa(DateOnly vencimento, int dias, Func<DateOnly, bool> ehDiaUtil)
    {
        ArgumentNullException.ThrowIfNull(ehDiaUtil);
        var baseDaConta = dias <= 0 ? vencimento : ProximoDiaUtil(vencimento, ehDiaUtil);
        return ProximoDiaUtil(baseDaConta.AddDays(dias), ehDiaUtil);
    }

    /// <summary>Dias de atraso contados do vencimento efetivo (o próximo dia útil, se caiu em feriado ou fim de semana).</summary>
    public static int DiasEmAtraso(ParcelaParaCobranca parcela, DateOnly dia, Func<DateOnly, bool> ehDiaUtil)
    {
        ArgumentNullException.ThrowIfNull(parcela);
        var efetivo = ProximoDiaUtil(parcela.Vencimento, ehDiaUtil);
        return Math.Max(0, dia.DayNumber - efetivo.DayNumber);
    }

    public static DateOnly ProximoDiaUtil(DateOnly data, Func<DateOnly, bool> ehDiaUtil)
    {
        ArgumentNullException.ThrowIfNull(ehDiaUtil);
        var d = data;
        for (var i = 0; i < 31 && !ehDiaUtil(d); i++)
        {
            d = d.AddDays(1);
        }

        return d;
    }

    private static EtapaDaRegua? EtapaDevida(
        ParcelaParaCobranca parcela,
        DateOnly dia,
        IReadOnlyList<EtapaDaRegua> etapas,
        int tolerancia,
        IReadOnlySet<MarcaDeEtapa> feitas,
        Func<DateOnly, bool> ehDiaUtil,
        OrigemDoTitulo origem)
    {
        var candidatas = origem == OrigemDoTitulo.Convenio
            ? etapas.Where(e => e.DiasEmRelacaoAoVencimento > 0)
            : etapas;

        // Etapa mais avançada já feita para esta parcela: nada anterior a ela volta.
        var maisAvancadaFeita = candidatas
            .Where(e => feitas.Contains(new MarcaDeEtapa(parcela.ParcelaId, e.Id)))
            .Select(e => (int?)e.DiasEmRelacaoAoVencimento)
            .Max();

        return candidatas
            .Where(e => maisAvancadaFeita is null || e.DiasEmRelacaoAoVencimento > maisAvancadaFeita)
            .Where(e => !feitas.Contains(new MarcaDeEtapa(parcela.ParcelaId, e.Id)))
            .Select(e => (Etapa: e, Data: DataDaEtapa(parcela.Vencimento, e.DiasEmRelacaoAoVencimento, ehDiaUtil)))
            .Where(x => x.Data <= dia && dia.DayNumber - x.Data.DayNumber <= tolerancia)
            // Lembrete e "vence hoje" não saem atrasados: depois do vencimento efetivo o texto deles seria falso.
            .Where(x => x.Etapa.DiasEmRelacaoAoVencimento > 0 || dia <= ProximoDiaUtil(parcela.Vencimento, ehDiaUtil))
            .OrderByDescending(x => x.Etapa.DiasEmRelacaoAoVencimento)
            .Select(x => x.Etapa)
            .FirstOrDefault();
    }

    /// <summary>Escolhe o canal possível para falar com o devedor, respeitando pedido para parar, autorização e contato.</summary>
    public static (CanalDeCobranca Canal, string? Destino, string? Motivo) EscolherCanal(CanalDeCobranca pedido, ParcelaParaCobranca contato, bool recusouNaRegua)
    {
        if (pedido == CanalDeCobranca.AvisoInterno)
        {
            return (CanalDeCobranca.AvisoInterno, null, null);
        }

        if (recusouNaRegua || contato.PediuParaNaoReceber)
        {
            return (CanalDeCobranca.AvisoInterno, null,
                "O paciente pediu para não receber mensagens de cobrança. A régua não fala com ele; a equipe decide se e como entrar em contato.");
        }

        var emailOk = contato.AutorizaEmail && EmailValido(contato.Email);
        var whatsOk = contato.AutorizaWhatsApp && TelefoneValido(contato.Telefone);
        if (pedido == CanalDeCobranca.Email)
        {
            if (emailOk)
            {
                return (CanalDeCobranca.Email, contato.Email!.Trim(), null);
            }

            if (whatsOk)
            {
                return (CanalDeCobranca.TarefaWhatsApp, contato.Telefone, "Sem e-mail autorizado no cadastro; a etapa virou tarefa de WhatsApp.");
            }
        }
        else
        {
            if (whatsOk)
            {
                return (CanalDeCobranca.TarefaWhatsApp, contato.Telefone, null);
            }

            if (emailOk)
            {
                return (CanalDeCobranca.Email, contato.Email!.Trim(), "Sem WhatsApp autorizado no cadastro; a etapa virou e-mail.");
            }
        }

        return (CanalDeCobranca.AvisoInterno, null,
            "Sem canal autorizado (e-mail ou WhatsApp) ou sem contato no cadastro. Atualize o cadastro e a autorização do paciente, ou entre em contato pela recepção.");
    }

    /// <summary>A mesma regra do cadastro (Contraparte.EmailValido, D036).</summary>
    public static bool EmailValido(string? email) => CDML.Dominio.Cadastros.Contraparte.EmailValido(email);

    /// <summary>Celular brasileiro com DDD (10 ou 11 dígitos), com ou sem o 55 na frente.</summary>
    public static string? TelefoneParaWhatsApp(string? telefone)
    {
        if (string.IsNullOrWhiteSpace(telefone))
        {
            return null;
        }

        var digitos = new string(telefone.Where(char.IsAsciiDigit).ToArray());
        if (digitos.Length is 12 or 13 && digitos.StartsWith("55", StringComparison.Ordinal))
        {
            return digitos;
        }

        return digitos.Length is 10 or 11 ? "55" + digitos : null;
    }

    public static bool TelefoneValido(string? telefone) => TelefoneParaWhatsApp(telefone) is not null;

    private static string DescreverPausa(PausaDaCobranca pausa) => pausa.Motivo switch
    {
        MotivoDaPausa.PromessaDePagamento => $"Pausada: promessa de pagamento até {ValoresDaMensagem.Data(pausa.Ate)}.",
        MotivoDaPausa.Contestacao => $"Pausada: o paciente contestou a cobrança; em análise até {ValoresDaMensagem.Data(pausa.Ate)}.",
        _ => $"Pausada a pedido do paciente até {ValoresDaMensagem.Data(pausa.Ate)}."
    };
}
