using System.Globalization;
using CDML.Aplicacao.Acesso;
using CDML.Aplicacao.Financeiro;
using CDML.Aplicacao.Financeiro.Dados;
using CDML.Aplicacao.Portas;
using CDML.Aplicacao.Recepcao;
using CDML.Dominio.Acesso;
using CDML.Dominio.Cadastros;
using CDML.Dominio.Consultorio;
using CDML.Dominio.Faturamento;
using CDML.Dominio.Financeiro;
using CDML.Dominio.Portal;
using CDML.Dominio.Recepcao;

namespace CDML.Aplicacao.Portal;

/// <summary>
/// O portal do paciente sobre o mesmo banco do sistema (decisão do dono, 19/11/2026). A regra de quem vê o quê mora aqui: toda
/// consulta filtra pelo paciente da sessão. A entrada não diz se o usuário existe e gasta o mesmo tempo nos dois casos; cinco
/// senhas erradas bloqueiam por 15 minutos. Marcar pelo portal segue a regra do particular: paga ao marcar (PIX) ou na chegada.
/// </summary>
public sealed class ServicoDoPortalDoPaciente(IDadosDoFinanceiro dados, IUsuarioAtual usuario, IRelogio relogio, ICalendarioDeDiasUteis calendario,
    IHashDeSenha hash, IGeradorDePix pix)
    : BaseDaRecepcao(dados, usuario, relogio, calendario), IServicoDoPortalDoPaciente
{
    /// <summary>A mesma frase para usuário desconhecido, senha errada e acesso bloqueado (auditoria de 19/11): a entrada não revela quem tem conta.</summary>
    public const string FraseDaEntradaRecusada =
        "Usuário ou senha não conferem. Confira e tente de novo. Depois de 5 tentativas erradas, a entrada espera 15 minutos; ou peça uma senha nova na recepção.";
    public const string FraseDoBloqueio = "Muitas tentativas erradas. Tente de novo em 15 minutos ou peça uma senha nova na recepção.";
    public const string FraseDaProvisoriaVencida = "Esta senha provisória venceu: ela vale 72 horas. Peça uma senha nova na recepção.";

    private static readonly CultureInfo PtBrLocal = CultureInfo.GetCultureInfo("pt-BR");

    public async Task<EntradaNoPortal> EntrarAsync(string? usuario, string? senha, CancellationToken ct = default)
    {
        var nome = RegrasDoAcessoDoPaciente.Normalizar(usuario ?? string.Empty);
        if (nome.Length == 0 || string.IsNullOrEmpty(senha)) return new EntradaNoPortal(null, "Informe o usuário e a senha.");

        var acesso = await Dados.PrimeiroAsync(Dados.Consultar<AcessoDoPaciente>().Where(a => a.Usuario == nome), ct).ConfigureAwait(false);
        if (acesso is null || !acesso.Ativo)
        {
            hash.ConferirEmVao(senha);
            return new EntradaNoPortal(null, FraseDaEntradaRecusada);
        }

        if (acesso.EstaBloqueado(Agora))
        {
            hash.ConferirEmVao(senha);
            return new EntradaNoPortal(null, FraseDaEntradaRecusada);
        }

        var conferencia = hash.Conferir(senha, acesso.HashDaSenha);
        if (conferencia == ConferenciaDeSenha.Errada)
        {
            acesso.RegistrarFalha(Agora);
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
            return new EntradaNoPortal(null, FraseDaEntradaRecusada);
        }

        // Só depois da senha certa: quem não a sabe não descobre que o acesso existe nem que a senha venceu.
        if (acesso.ProvisoriaVencida(Agora)) return new EntradaNoPortal(null, FraseDaProvisoriaVencida);

        if (conferencia == ConferenciaDeSenha.CertaPrecisaRecalcular && !acesso.TrocarSenhaNoProximoAcesso) acesso.TrocarSenha(hash.Calcular(senha));
        acesso.RegistrarEntrada(Agora);
        Dados.Adicionar(RegistroDeAuditoria.Novo("portal.entrada", nameof(AcessoDoPaciente), acesso.Id, $"Entrada no portal (usuário {acesso.Usuario})", null,
            new Autor(null, RegrasDoPortal.AutorDoPortal), Agora));
        await Dados.SalvarAsync(ct).ConfigureAwait(false);
        return new EntradaNoPortal(await MontarSessaoAsync(acesso, ct).ConfigureAwait(false), null);
    }

    public async Task<SessaoDoPortal?> SessaoAsync(Guid acessoId, Guid carimbo, CancellationToken ct = default)
    {
        var acesso = await Dados.PrimeiroAsync(Dados.Ler<AcessoDoPaciente>().Where(a => a.Id == acessoId), ct).ConfigureAwait(false);
        if (acesso is null || !acesso.Ativo || acesso.CarimboDeSeguranca != carimbo) return null;
        return await MontarSessaoAsync(acesso, ct).ConfigureAwait(false);
    }

    public async Task<Resultado<SessaoDoPortal>> TrocarSenhaAsync(Guid acessoId, string? atual, string? nova, string? confirmacao, CancellationToken ct = default)
    {
        var acesso = await Dados.PrimeiroAsync(Dados.Consultar<AcessoDoPaciente>().Where(a => a.Id == acessoId && a.Ativo), ct).ConfigureAwait(false);
        if (acesso is null) return Resultado.Falha<SessaoDoPortal>("A sessão acabou. Entre de novo.", "sessao");
        // Segurança (auditoria de 19/11): a senha atual conta para o mesmo limite da entrada; ao bloquear, a sessão cai.
        if (acesso.EstaBloqueado(Agora)) return Resultado.Falha<SessaoDoPortal>(FraseDoBloqueio, "atual");
        if (string.IsNullOrEmpty(atual) || hash.Conferir(atual, acesso.HashDaSenha) == ConferenciaDeSenha.Errada)
        {
            if (acesso.RegistrarFalha(Agora))
            {
                acesso.EncerrarSessoes();
                await Dados.SalvarAsync(ct).ConfigureAwait(false);
                return Resultado.Falha<SessaoDoPortal>(FraseDoBloqueio, "atual");
            }

            await Dados.SalvarAsync(ct).ConfigureAwait(false);
            return Resultado.Falha<SessaoDoPortal>("A senha atual não confere. Use a senha da folha ou do e-mail da clínica.", "atual");
        }

        if (string.Equals(atual, nova, StringComparison.Ordinal))
        {
            return Resultado.Falha<SessaoDoPortal>("A senha nova tem de ser diferente da senha atual.", "nova");
        }

        if (PoliticaDeSenha.Conferir(nova, acesso.Usuario) is { } recusa) return Resultado.Falha<SessaoDoPortal>(recusa, "nova");
        if (!string.Equals(nova, confirmacao, StringComparison.Ordinal))
        {
            return Resultado.Falha<SessaoDoPortal>("A confirmação não é igual à senha nova. Digite de novo.", "confirmacao");
        }

        acesso.TrocarSenha(hash.Calcular(nova!));
        Dados.Adicionar(RegistroDeAuditoria.Novo("portal.senha-trocada", nameof(AcessoDoPaciente), acesso.Id, $"Senha do portal trocada pelo paciente (usuário {acesso.Usuario})",
            null, new Autor(null, RegrasDoPortal.AutorDoPortal), Agora));
        await Dados.SalvarAsync(ct).ConfigureAwait(false);
        return Resultado.Ok((await MontarSessaoAsync(acesso, ct).ConfigureAwait(false))!);
    }

    public async Task<InicioDoPortal> InicioAsync(Guid pacienteId, CancellationToken ct = default)
    {
        var consultas = await ConsultasAsync(pacienteId, ct).ConfigureAwait(false);
        var documentos = await DocumentosAsync(pacienteId, ct).ConfigureAwait(false);
        var pendencias = await PendenciasAsync(pacienteId, ct).ConfigureAwait(false);
        var futuras = consultas.Where(c => c.Futura).OrderBy(c => c.Data).ThenBy(c => c.Inicio).ToList();
        return new InicioDoPortal(futuras.FirstOrDefault(), futuras.Count, documentos.Count, pendencias.Sum(p => p.Valor), pendencias.Count);
    }

    public async Task<IReadOnlyList<ConsultaNoPortal>> ConsultasAsync(Guid pacienteId, CancellationToken ct = default)
    {
        var linhas = await Dados.ListarAsync(
            from a in Dados.Ler<Agendamento>().Where(a => a.PacienteId == pacienteId && !a.SemHorario)
            join p in Dados.Ler<ProfissionalDaClinica>() on a.ProfissionalId equals p.Id
            select new { A = a, Profissional = p.Nome }, ct).ConfigureAwait(false);
        var particulares = linhas.Where(l => l.A.ConvenioId == null).Select(l => l.A.Id).ToList();
        var pagos = particulares.Count == 0 ? [] : (await Dados.ListarAsync(Dados.Ler<RecebimentoNoBalcao>()
            .Where(r => particulares.Contains(r.AgendamentoId) && r.EstornadoEm == null).Select(r => r.AgendamentoId), ct).ConfigureAwait(false)).ToHashSet();
        var hoje = Hoje;
        return linhas
            .Select(l => new ConsultaNoPortal(l.A.Id, l.A.Data, l.A.Inicio, l.Profissional, Agendamento.Rotulo(l.A.Tipo), RegrasDoPortal.RotuloDaSituacao(l.A.Situacao),
                l.A.Data >= hoje && (l.A.Aberto || l.A.Situacao == SituacaoDoAgendamento.Chegou), l.A.ConvenioId == null, pagos.Contains(l.A.Id)))
            .OrderByDescending(c => c.Futura).ThenBy(c => c.Futura ? c.Data.DayNumber : -c.Data.DayNumber).ThenBy(c => c.Inicio)
            .ToList();
    }

    public async Task<IReadOnlyList<DocumentoNoPortal>> DocumentosAsync(Guid pacienteId, CancellationToken ct = default)
    {
        var lista = new List<DocumentoNoPortal>();
        var autor = await CDML.Aplicacao.Consultorio.AutorDoRegistroClinico.ResolverAsync(Dados, ct).ConfigureAwait(false);
        foreach (var r in await Dados.ListarAsync(Dados.Ler<Prescricao>().Where(x => x.PacienteId == pacienteId), ct).ConfigureAwait(false))
            lista.Add(new DocumentoNoPortal("receita", r.Id, "Receita", DataNaClinica(r.EmitidaEm), autor(r.ProfissionalNome)!));
        foreach (var a in await Dados.ListarAsync(Dados.Ler<Atestado>().Where(x => x.PacienteId == pacienteId), ct).ConfigureAwait(false))
            lista.Add(new DocumentoNoPortal("atestado", a.Id, a.Dias == 1 ? "Atestado de 1 dia" : $"Atestado de {a.Dias} dias", a.Data, autor(a.ProfissionalNome)!));
        foreach (var e in await Dados.ListarAsync(Dados.Ler<PedidoDeExame>().Where(x => x.PacienteId == pacienteId), ct).ConfigureAwait(false))
            lista.Add(new DocumentoNoPortal("exame", e.Id, $"Pedido de exame: {e.Exame}", DataNaClinica(e.PedidoEm), autor(e.ProfissionalNome)!));
        foreach (var d in await Dados.ListarAsync(Dados.Ler<DocumentoClinico>().Where(x => x.PacienteId == pacienteId), ct).ConfigureAwait(false))
            lista.Add(new DocumentoNoPortal("documento", d.Id, d.Titulo, d.Data, autor(d.ProfissionalNome)!));
        foreach (var r in await Dados.ListarAsync(Dados.Ler<RecebimentoNoBalcao>().Where(x => x.PacienteId == pacienteId && x.EstornadoEm == null), ct).ConfigureAwait(false))
            lista.Add(new DocumentoNoPortal("recibo", r.Id, $"Recibo nº {r.Numero}", r.Data, "Recepção"));
        return lista.OrderByDescending(d => d.Data).ThenBy(d => d.Titulo, StringComparer.Create(PtBrLocal, true)).ToList();
    }

    public async Task<DocumentoParaImprimir?> DocumentoAsync(Guid pacienteId, string tipo, Guid id, CancellationToken ct = default)
    {
        var paciente = await NomeAsync(pacienteId, ct).ConfigureAwait(false);
        if (paciente is null) return null;
        var autor = await CDML.Aplicacao.Consultorio.AutorDoRegistroClinico.ResolverAsync(Dados, ct).ConfigureAwait(false);
        switch (tipo)
        {
            case "receita":
                var r = await Dados.PrimeiroAsync(Dados.Ler<Prescricao>().Where(x => x.Id == id && x.PacienteId == pacienteId), ct).ConfigureAwait(false);
                return r is null ? null : new DocumentoParaImprimir(tipo, r.Id, "Receita", DataNaClinica(r.EmitidaEm), autor(r.ProfissionalNome)!, paciente, null, r.Itens,
                    r.Orientacoes is { } o ? [new LinhaDoDocumento("Orientações", o)] : []);
            case "atestado":
                var a = await Dados.PrimeiroAsync(Dados.Ler<Atestado>().Where(x => x.Id == id && x.PacienteId == pacienteId), ct).ConfigureAwait(false);
                if (a is null) return null;
                var linhas = new List<LinhaDoDocumento>
                {
                    new("Afastamento", a.Dias == 1 ? $"1 dia, a partir de {a.Data:dd/MM/yyyy}" : $"{a.Dias} dias, a partir de {a.Data:dd/MM/yyyy}"),
                };
                if (a.Cid is { } cid) linhas.Add(new LinhaDoDocumento("CID (autorizado pelo paciente)", cid));
                if (a.Observacao is { } obs) linhas.Add(new LinhaDoDocumento("Observação", obs));
                return new DocumentoParaImprimir(tipo, a.Id, "Atestado", a.Data, autor(a.ProfissionalNome)!, paciente, a.Codigo, [], linhas);
            case "exame":
                var e = await Dados.PrimeiroAsync(Dados.Ler<PedidoDeExame>().Where(x => x.Id == id && x.PacienteId == pacienteId), ct).ConfigureAwait(false);
                return e is null ? null : new DocumentoParaImprimir(tipo, e.Id, "Pedido de exame", DataNaClinica(e.PedidoEm), autor(e.ProfissionalNome)!, paciente, null, [e.Exame],
                    e.Indicacao is { } ind ? [new LinhaDoDocumento("Indicação", ind)] : []);
            case "documento":
                var d = await Dados.PrimeiroAsync(Dados.Ler<DocumentoClinico>().Where(x => x.Id == id && x.PacienteId == pacienteId), ct).ConfigureAwait(false);
                if (d is null) return null;
                var ld = new List<LinhaDoDocumento>();
                if (d.Especialidade is { } esp) ld.Add(new LinhaDoDocumento("Especialidade", esp));
                if (d.Texto is { } tx) ld.Add(new LinhaDoDocumento("Texto", tx));
                if (d.Cid is { } dc) ld.Add(new LinhaDoDocumento("CID", dc));
                return new DocumentoParaImprimir(tipo, d.Id, d.Titulo, d.Data, autor(d.ProfissionalNome)!, paciente, d.Codigo, d.Itens, ld);
            case "recibo":
                var rb = await Dados.PrimeiroAsync(Dados.Ler<RecebimentoNoBalcao>().Where(x => x.Id == id && x.PacienteId == pacienteId && x.EstornadoEm == null), ct)
                    .ConfigureAwait(false);
                return rb is null ? null : new DocumentoParaImprimir(tipo, rb.Id, $"Recibo nº {rb.Numero}", rb.Data, "Recepção", paciente, null, [],
                [
                    new("Referente a", rb.Referente),
                    new("Valor recebido", rb.Total.ToString("C", PtBrLocal)),
                ]);
            default:
                return null;
        }
    }

    public async Task<IReadOnlyList<PendenciaNoPortal>> PendenciasAsync(Guid pacienteId, CancellationToken ct = default)
    {
        var config = await Dados.PrimeiroAsync(Dados.Ler<ConfiguracaoDoFinanceiro>(), ct).ConfigureAwait(false);
        var lista = new List<PendenciaNoPortal>();

        // 1) Contas a receber do paciente com saldo (inclusive a do atendimento já lançada).
        var titulos = await Dados.ListarAsync(Dados.Ler<Titulo>()
            .Where(t => t.ContraparteId == pacienteId && t.Natureza == NaturezaDoTitulo.Receber && t.CanceladoEm == null), ct).ConfigureAwait(false);
        var chavesComTitulo = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in titulos)
        {
            if (t.ChaveDeOrigem is { } ch) chavesComTitulo.Add(ch);
            var saldo = t.Parcelas.Sum(p => p.Saldo);
            if (saldo <= 0) continue;
            var vence = t.Parcelas.Where(p => p.Saldo > 0).Select(p => (DateOnly?)p.Vencimento).Min();
            var (pixGerado, semPix) = Pix(config, saldo, $"T{t.Id:N}"[..25]);
            lista.Add(new PendenciaNoPortal($"titulo:{t.Id:N}", t.Descricao, vence, saldo, pixGerado, semPix));
        }

        // 2) Consultas particulares marcadas (de hoje em diante) ainda sem pagamento nem conta: o valor da tabela do particular.
        var hoje = Hoje;
        var abertas = await Dados.ListarAsync(Dados.Ler<Agendamento>().Where(a => a.PacienteId == pacienteId && a.ConvenioId == null && a.Data >= hoje
            && (a.Situacao == SituacaoDoAgendamento.Agendado || a.Situacao == SituacaoDoAgendamento.Confirmado || a.Situacao == SituacaoDoAgendamento.Chegou)), ct)
            .ConfigureAwait(false);
        if (abertas.Count > 0)
        {
            var ids = abertas.Select(a => a.Id).ToList();
            var pagos = (await Dados.ListarAsync(Dados.Ler<RecebimentoNoBalcao>().Where(r => ids.Contains(r.AgendamentoId) && r.EstornadoEm == null)
                .Select(r => r.AgendamentoId), ct).ConfigureAwait(false)).ToHashSet();
            var precos = await Dados.ListarAsync(Dados.Ler<PrecoDoParticular>(), ct).ConfigureAwait(false);
            var nomes = await NomesDosProfissionaisAsync(abertas.Select(a => a.ProfissionalId), ct).ConfigureAwait(false);
            foreach (var a in abertas.OrderBy(a => a.Data).ThenBy(a => a.Inicio))
            {
                if (pagos.Contains(a.Id) || chavesComTitulo.Contains(ServicoDoBalcao.ChaveDoAtendimento(a.Id))) continue;
                var preco = TabelaDoParticular.PrecoPara(precos, a.Tipo, a.CodigoDoProcedimento, a.ProfissionalId, a.Data);
                if (preco is null || preco.Valor <= 0) continue;
                var (pixGerado, semPix) = Pix(config, preco.Valor, $"A{a.Id:N}"[..25]);
                lista.Add(new PendenciaNoPortal($"atendimento:{a.Id:N}",
                    $"{preco.Descricao} com {nomes.GetValueOrDefault(a.ProfissionalId, "o profissional")} em {a.Data:dd/MM/yyyy} às {a.Inicio:HH\\:mm}",
                    a.Data, preco.Valor, pixGerado, semPix));
            }
        }

        return lista;
    }

    public async Task<IReadOnlyList<ProfissionalNoPortal>> ProfissionaisAsync(CancellationToken ct = default)
    {
        var linhas = await Dados.ListarAsync(
            from g in Dados.Ler<AgendaDoProfissional>().Where(g => !g.PorOrdemDeChegada)
            join p in Dados.Ler<ProfissionalDaClinica>().Where(p => p.Ativo) on g.Id equals p.Id
            select new { p.Id, p.Nome, g.DuracaoEmMinutos }, ct).ConfigureAwait(false);
        return linhas.OrderBy(l => l.Nome, StringComparer.Create(PtBrLocal, true)).Select(l => new ProfissionalNoPortal(l.Id, l.Nome, l.DuracaoEmMinutos)).ToList();
    }

    public async Task<IReadOnlyList<TimeOnly>> HorariosLivresAsync(Guid profissionalId, DateOnly data, CancellationToken ct = default)
    {
        if (data < Hoje || data > Hoje.AddDays(RegrasDoPortal.DiasParaMarcar)) return [];
        var agenda = await Dados.PrimeiroAsync(Dados.Ler<AgendaDoProfissional>().Where(a => a.Id == profissionalId && !a.PorOrdemDeChegada), ct).ConfigureAwait(false);
        if (agenda is null) return [];
        var doDia = await Dados.ListarAsync(Dados.Ler<Agendamento>().Where(a => a.ProfissionalId == profissionalId && a.Data == data), ct).ConfigureAwait(false);
        var bloqueios = await BloqueiosAtivosAsync(data, data, ct).ConfigureAwait(false);
        return RegrasDaAgenda.HorariosLivres(agenda, data, doDia, bloqueios, Feriado(data), AgoraNaClinica).Select(h => h.Inicio).ToList();
    }

    public async Task<Resultado<MarcacaoNoPortal>> MarcarAsync(Guid pacienteId, Guid profissionalId, DateOnly data, TimeOnly inicio, CancellationToken ct = default)
    {
        var paciente = await Dados.PrimeiroAsync(Dados.Ler<Contraparte>().Where(c => c.Id == pacienteId && c.Tipo == TipoDeContraparte.Paciente && c.Ativa), ct)
            .ConfigureAwait(false);
        if (paciente is null) return Resultado.Falha<MarcacaoNoPortal>("O seu cadastro não está ativo. Fale com a recepção.", "paciente");
        if (data < Hoje || data > Hoje.AddDays(RegrasDoPortal.DiasParaMarcar))
        {
            return Resultado.Falha<MarcacaoNoPortal>($"Escolha um dia de hoje até {Hoje.AddDays(RegrasDoPortal.DiasParaMarcar):dd/MM/yyyy}.", "data");
        }

        var agenda = await Dados.PrimeiroAsync(Dados.Ler<AgendaDoProfissional>().Where(a => a.Id == profissionalId && !a.PorOrdemDeChegada), ct).ConfigureAwait(false);
        var profissional = await Dados.PrimeiroAsync(Dados.Ler<ProfissionalDaClinica>().Where(p => p.Id == profissionalId && p.Ativo).Select(p => p.Nome), ct).ConfigureAwait(false);
        if (agenda is null || profissional is null) return Resultado.Falha<MarcacaoNoPortal>("Este profissional não tem agenda aberta pelo portal. Escolha outro.", "profissional");

        var abertasDoPaciente = await Dados.ListarAsync(Dados.Ler<Agendamento>().Where(a => a.PacienteId == pacienteId && a.Data >= Hoje
            && (a.Situacao == SituacaoDoAgendamento.Agendado || a.Situacao == SituacaoDoAgendamento.Confirmado)), ct).ConfigureAwait(false);
        if (abertasDoPaciente.Any(a => a.ProfissionalId == profissionalId && a.Data == data))
        {
            return Resultado.Falha<MarcacaoNoPortal>($"Você já tem horário com {profissional} neste dia. Veja em Consultas.", "data");
        }

        if (abertasDoPaciente.Count(a => a.CriadoPorNome == RegrasDoPortal.AutorDoPortal) >= RegrasDoPortal.MarcacoesAbertasNoPortal)
        {
            return Resultado.Falha<MarcacaoNoPortal>(
                $"Você já tem {RegrasDoPortal.MarcacoesAbertasNoPortal} consultas marcadas pelo portal. Para outra, fale com a recepção.", "data");
        }

        var livres = await HorariosLivresAsync(profissionalId, data, ct).ConfigureAwait(false);
        if (!livres.Contains(inicio)) return Resultado.Falha<MarcacaoNoPortal>("Este horário acabou de ser ocupado. Escolha outro.", "inicio");

        Agendamento marcado;
        try
        {
            marcado = Agendamento.Marcar(pacienteId, profissionalId, data, inicio, agenda.DuracaoEmMinutos, TipoDeAgendamento.Consulta, null, false,
                agenda.ProcedimentoDaConsulta, "Marcada pelo portal do paciente", new Autor(null, RegrasDoPortal.AutorDoPortal), Agora);
        }
        catch (RegraVioladaException ex)
        {
            return Resultado.Falha<MarcacaoNoPortal>(ex.Message, ex.Campo);
        }

        Dados.Adicionar(marcado);
        Dados.Adicionar(RegistroDeAuditoria.Novo("portal.consulta-marcada", nameof(Agendamento), marcado.Id,
            $"Consulta de {paciente.Nome} com {profissional} em {data:dd/MM/yyyy} às {inicio:HH\\:mm} marcada pelo portal", null,
            new Autor(null, RegrasDoPortal.AutorDoPortal), Agora));
        await Dados.SalvarAsync(ct).ConfigureAwait(false);

        var precos = await Dados.ListarAsync(Dados.Ler<PrecoDoParticular>().Where(p => p.Tipo == TipoDeAgendamento.Consulta), ct).ConfigureAwait(false);
        var preco = TabelaDoParticular.PrecoPara(precos, TipoDeAgendamento.Consulta, marcado.CodigoDoProcedimento, profissionalId, data);
        var config = await Dados.PrimeiroAsync(Dados.Ler<ConfiguracaoDoFinanceiro>(), ct).ConfigureAwait(false);
        var (pixGerado, semPix) = preco is { Valor: > 0 } ? Pix(config, preco.Valor, $"A{marcado.Id:N}"[..25]) : (null, null);
        var frase = preco is not { Valor: > 0 }
            ? "O valor é informado na chegada, na recepção."
            : pixGerado is not null
                ? "Pague agora pelo PIX abaixo ou na chegada, na recepção. O pagamento por PIX aparece para a clínica pelo extrato."
                : semPix ?? "Pague na chegada, na recepção.";
        return Resultado.Ok(new MarcacaoNoPortal(marcado.Id, data, inicio, profissional, preco?.Valor, pixGerado, frase));
    }

    private (PixGerado?, string?) Pix(ConfiguracaoDoFinanceiro? config, decimal valor, string identificador)
    {
        if (config is null || string.IsNullOrWhiteSpace(config.ChavePix) || string.IsNullOrWhiteSpace(config.NomeDoRecebedor) || string.IsNullOrWhiteSpace(config.CidadeDoRecebedor))
        {
            return (null, "O pagamento por PIX ainda não está ligado na clínica: pague na chegada, na recepção.");
        }

        return (pix.Gerar(new CobrancaPix(config.ChavePix, config.NomeDoRecebedor, config.CidadeDoRecebedor, valor, identificador, null)), null);
    }

    private async Task<SessaoDoPortal?> MontarSessaoAsync(AcessoDoPaciente acesso, CancellationToken ct)
    {
        var nome = await NomeAsync(acesso.PacienteId, ct).ConfigureAwait(false) ?? "Paciente";
        var primeiro = nome.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? nome;
        return new SessaoDoPortal(acesso.Id, acesso.PacienteId, nome, primeiro, acesso.CarimboDeSeguranca, acesso.TrocarSenhaNoProximoAcesso);
    }

    private async Task<string?> NomeAsync(Guid pacienteId, CancellationToken ct)
    {
        var l = await Dados.PrimeiroAsync(
            from c in Dados.Ler<Contraparte>().Where(c => c.Id == pacienteId)
            join f in Dados.Ler<Paciente>() on c.Id equals f.Id into fichas
            from f in fichas.DefaultIfEmpty()
            select new { c.Nome, NomeSocial = f == null ? null : f.NomeSocial }, ct).ConfigureAwait(false);
        return l is null ? null : Paciente.NomeParaChamar(l.Nome, l.NomeSocial);
    }

    private async Task<Dictionary<Guid, string>> NomesDosProfissionaisAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var lista = ids.Distinct().ToList();
        return (await Dados.ListarAsync(Dados.Ler<ProfissionalDaClinica>().Where(p => lista.Contains(p.Id)).Select(p => new { p.Id, p.Nome }), ct).ConfigureAwait(false))
            .ToDictionary(p => p.Id, p => p.Nome);
    }

    private static DateOnly DataNaClinica(DateTimeOffset quando) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(quando, FusoDaClinica).DateTime);

    private static readonly TimeZoneInfo FusoDaClinica = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
}
