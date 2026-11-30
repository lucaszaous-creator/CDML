using CDML.Aplicacao.Financeiro;
using CDML.Aplicacao.Financeiro.Dados;
using CDML.Aplicacao.Financeiro.Servicos;
using CDML.Aplicacao.Portas;
using CDML.Dominio.Acesso;
using CDML.Dominio.Financeiro;
using CDML.Dominio.Recursos;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CDML.Aplicacao.Recursos;

/// <summary>
/// A pergunta única do sistema sobre um recurso: "está ligado para quem está na tela?". Recurso desconhecido: ligado. Vale na
/// hora: a resposta vem de um retrato em memória de no máximo <see cref="CacheDosRecursos.Validade"/>, refeito a cada mudança.
/// </summary>
public interface IServicoDeRecursos
{
    /// <summary>Para quem está na tela (usuário, o perfil dele e o ambiente desta instalação).</summary>
    Task<bool> EstaLigadoAsync(string chave, CancellationToken ct = default);

    /// <summary>Para um usuário qualquer (nulo: só o ambiente e o padrão; é o caso do paciente no portal).</summary>
    Task<bool> EstaLigadoParaAsync(string chave, Guid? usuarioId, CancellationToken ct = default);

    /// <summary>As chaves desligadas para quem está na tela (o menu e as rotas leem de uma vez).</summary>
    Task<IReadOnlySet<string>> DesligadosAsync(CancellationToken ct = default);
}

/// <summary>Um recurso na lista de Configuração › Recursos.</summary>
/// <param name="LigadoAqui">O estado no ambiente desta instalação (sem contar perfil e usuário).</param>
/// <param name="Excecoes">Quantas regras de perfil e de usuário mudam esse estado para alguém.</param>
/// <param name="Ambiente">O ambiente desta instalação (o interruptor da linha muda a regra dele).</param>
/// <param name="LigadoPara">v98: para quantas pessoas ativas está ligado agora (usuário, perfil, ambiente e padrão).</param>
/// <param name="Pessoas">v98: quantas pessoas ativas a clínica tem.</param>
/// <param name="NovoDesde">v98: a rodada da função nova (nasce em teste); nulo nos recursos de antes.</param>
public sealed record RecursoNaLista(string Chave, string Nome, string Descricao, string Area, string Onde, bool LigadoPorPadrao, bool LigadoAqui, int Excecoes,
    DateTimeOffset? MudouEm, string? MudouPor, string Ambiente, int LigadoPara = 0, int Pessoas = 0, string? NovoDesde = null);

/// <summary>Um escopo no detalhe: o alvo, como a tela o mostra, e o estado (nulo: herda).</summary>
public sealed record EstadoNoEscopo(EscopoDoRecurso Escopo, string Alvo, string Nome, bool? Ligado, bool Atual = false);

/// <summary>Uma linha da trilha, como a tela a mostra.</summary>
public sealed record LinhaDaTrilhaDoRecurso(DateTimeOffset Em, string Por, string AlvoNome, bool? De, bool? Para, string? Motivo);

/// <summary>O detalhe de um recurso: ambientes, perfis, usuários com regra própria, quem pode receber uma e a trilha.</summary>
public sealed record DetalheDoRecurso(RecursoNaLista Recurso, IReadOnlyList<EstadoNoEscopo> Ambientes, IReadOnlyList<EstadoNoEscopo> Perfis,
    IReadOnlyList<EstadoNoEscopo> Usuarios, IReadOnlyList<EstadoNoEscopo> OutrosUsuarios, IReadOnlyList<LinhaDaTrilhaDoRecurso> Trilha);

/// <summary>O pedido de mudar um recurso num escopo. <paramref name="Ligado"/> nulo: o escopo volta a herdar.</summary>
public sealed record MudancaPedida(string Chave, EscopoDoRecurso Escopo, string Alvo, bool? Ligado, string? Motivo);

/// <summary>Configuração › Recursos: só o Master lê e muda (permissão Acessos.Recursos, que não se dá a outro perfil).</summary>
public interface IAdministracaoDeRecursos
{
    Task<IReadOnlyList<RecursoNaLista>> ListarAsync(CancellationToken ct = default);

    Task<DetalheDoRecurso?> DetalheAsync(string chave, CancellationToken ct = default);

    Task<Resultado> MudarAsync(MudancaPedida pedido, CancellationToken ct = default);

    /// <summary>
    /// v98, liberar aos poucos: um passo de cada vez (só para mim, para um perfil, para todos, recolher), num salvamento só,
    /// com cada regra mudada na trilha e na auditoria. <paramref name="perfilId"/> só no passo "para um perfil".
    /// </summary>
    Task<Resultado> LiberarAsync(string chave, PassoDaLiberacao passo, Guid? perfilId, string? motivo, CancellationToken ct = default);
}

/// <summary>O ambiente desta instalação (Production, Staging, Development), lido do host na partida.</summary>
public sealed record AmbienteDosRecursos(string Nome)
{
    public static readonly IReadOnlyList<(string Nome, string Rotulo)> Conhecidos =
        [("Production", "Produção"), ("Staging", "Homologação"), ("Development", "Desenvolvimento")];

    public static string Rotulo(string nome) => Conhecidos.FirstOrDefault(a => a.Nome == nome).Rotulo ?? nome;
}

/// <summary>
/// O retrato das regras e de quem é de qual perfil, guardado por pouco tempo (uma instalação, um processo). Toda mudança o
/// descarta na hora; outra instância que existisse veria a mudança em até <see cref="Validade"/>.
/// </summary>
public sealed class CacheDosRecursos
{
    public static readonly TimeSpan Validade = TimeSpan.FromSeconds(30);

    private readonly object _trava = new();
    private Retrato? _retrato;

    public sealed record Retrato(IReadOnlyList<RegraDeRecurso> Regras, IReadOnlyDictionary<Guid, Guid> PerfilDoUsuario, DateTimeOffset LidoEm);

    internal Retrato? Atual(DateTimeOffset agora)
    {
        lock (_trava) return _retrato is { } r && agora - r.LidoEm < Validade ? r : null;
    }

    internal void Guardar(Retrato retrato)
    {
        lock (_trava) _retrato = retrato;
    }

    public void Invalidar()
    {
        lock (_trava) _retrato = null;
    }
}

/// <summary>O serviço dos recursos: a consulta (todos) e a administração (só o Master), sobre a mesma porta de dados.</summary>
public sealed partial class ServicoDeRecursos(IDadosDoFinanceiro dados, IUsuarioAtual usuario, IRelogio relogio, CacheDosRecursos cache, AmbienteDosRecursos ambiente)
    : ServicoDoFinanceiro(dados, usuario, relogio), IServicoDeRecursos, IAdministracaoDeRecursos
{
    public const string FraseSoDoMaster = "Só o Master liga e desliga recursos.";

    public Task<bool> EstaLigadoAsync(string chave, CancellationToken ct = default) => EstaLigadoParaAsync(chave, Usuario.Id, ct);

    public async Task<bool> EstaLigadoParaAsync(string chave, Guid? usuarioId, CancellationToken ct = default)
    {
        if (CatalogoDeRecursos.Achar(chave) is null) return true;
        var r = await RetratoAsync(ct).ConfigureAwait(false);
        Guid? perfil = usuarioId is { } u && r.PerfilDoUsuario.TryGetValue(u, out var p) ? p : null;
        return DecisaoDoRecurso.EstaLigado(chave, r.Regras, ambiente.Nome, perfil, usuarioId);
    }

    public async Task<IReadOnlySet<string>> DesligadosAsync(CancellationToken ct = default)
    {
        var r = await RetratoAsync(ct).ConfigureAwait(false);
        var usuarioId = Usuario.Id;
        Guid? perfil = usuarioId is { } u && r.PerfilDoUsuario.TryGetValue(u, out var p) ? p : null;
        return CatalogoDeRecursos.Todos.Where(d => !DecisaoDoRecurso.EstaLigado(d.Chave, r.Regras, ambiente.Nome, perfil, usuarioId))
            .Select(d => d.Chave).ToHashSet(StringComparer.Ordinal);
    }

    private async Task<CacheDosRecursos.Retrato> RetratoAsync(CancellationToken ct)
    {
        if (cache.Atual(Agora) is { } atual) return atual;
        var regras = await Dados.ListarAsync(Dados.Ler<RegraDeRecurso>(), ct).ConfigureAwait(false);
        var perfis = await Dados.ListarAsync(Dados.Ler<Usuario>().Select(u => new { u.Id, u.PerfilId }), ct).ConfigureAwait(false);
        var retrato = new CacheDosRecursos.Retrato(regras, perfis.ToDictionary(x => x.Id, x => x.PerfilId), Agora);
        cache.Guardar(retrato);
        return retrato;
    }

    public async Task<IReadOnlyList<RecursoNaLista>> ListarAsync(CancellationToken ct = default)
    {
        ExigirLeitura(PermissoesDoAcesso.ConfigurarRecursos);
        var regras = await Dados.ListarAsync(Dados.Ler<RegraDeRecurso>(), ct).ConfigureAwait(false);
        var ultimas = (await Dados.ListarAsync(Dados.Ler<MudancaDeRecurso>().OrderByDescending(m => m.Em).Select(m => new { m.Chave, m.Em, m.PorNome }), ct).ConfigureAwait(false))
            .GroupBy(m => m.Chave).ToDictionary(g => g.Key, g => g.First());
        var pessoas = await PessoasAtivasAsync(ct).ConfigureAwait(false);
        return CatalogoDeRecursos.Todos.Select(d => Linha(d, regras, ultimas.TryGetValue(d.Chave, out var u) ? (u.Em, u.PorNome) : null, pessoas)).ToList();
    }

    /// <summary>As pessoas ativas e o perfil de cada uma: a base do "Para quem" (uma leitura para a lista inteira).</summary>
    private async Task<IReadOnlyList<(Guid Usuario, Guid Perfil)>> PessoasAtivasAsync(CancellationToken ct) =>
        (await Dados.ListarAsync(Dados.Ler<Usuario>().Where(u => u.Ativo).Select(u => new { u.Id, u.PerfilId }), ct).ConfigureAwait(false))
            .Select(u => (u.Id, u.PerfilId)).ToList();

    private RecursoNaLista Linha(DefinicaoDeRecurso d, IReadOnlyList<RegraDeRecurso> regras, (DateTimeOffset Em, string Por)? ultima,
        IReadOnlyList<(Guid Usuario, Guid Perfil)> pessoas)
    {
        var doRecurso = regras.Where(r => r.Chave == d.Chave).ToList();
        var aqui = doRecurso.FirstOrDefault(r => r.Escopo == EscopoDoRecurso.Ambiente && r.Alvo == ambiente.Nome)?.Ligado ?? d.LigadoPorPadrao;
        var excecoes = doRecurso.Count(r => r.Escopo != EscopoDoRecurso.Ambiente && r.Ligado != aqui);
        var (ligados, total) = AlcanceDoRecurso.Contar(d.Chave, doRecurso, ambiente.Nome, pessoas);
        return new RecursoNaLista(d.Chave, d.Nome, d.Descricao, d.Area, d.Onde, d.LigadoPorPadrao, aqui, excecoes, ultima?.Em, ultima?.Por, ambiente.Nome,
            ligados, total, d.NovoDesde);
    }

    public async Task<DetalheDoRecurso?> DetalheAsync(string chave, CancellationToken ct = default)
    {
        ExigirLeitura(PermissoesDoAcesso.ConfigurarRecursos);
        if (CatalogoDeRecursos.Achar(chave) is not { } d) return null;
        var regras = await Dados.ListarAsync(Dados.Ler<RegraDeRecurso>().Where(r => r.Chave == chave), ct).ConfigureAwait(false);
        var ultima = await Dados.PrimeiroAsync(Dados.Ler<MudancaDeRecurso>().Where(m => m.Chave == chave).OrderByDescending(m => m.Em), ct).ConfigureAwait(false);
        bool? Estado(EscopoDoRecurso e, string alvo) => regras.FirstOrDefault(r => r.Escopo == e && r.Alvo == alvo)?.Ligado;

        var ambientes = AmbienteDosRecursos.Conhecidos.Select(a => a.Nome).Append(ambiente.Nome).Distinct()
            .Select(a => new EstadoNoEscopo(EscopoDoRecurso.Ambiente, a, AmbienteDosRecursos.Rotulo(a), Estado(EscopoDoRecurso.Ambiente, a), a == ambiente.Nome)).ToList();
        var perfis = (await Dados.ListarAsync(Dados.Ler<Perfil>().OrderBy(p => p.Nome).Select(p => new { p.Id, p.Nome }), ct).ConfigureAwait(false))
            .Select(p => new EstadoNoEscopo(EscopoDoRecurso.Perfil, p.Id.ToString(), p.Nome, Estado(EscopoDoRecurso.Perfil, p.Id.ToString()))).ToList();
        var usuarios = await Dados.ListarAsync(Dados.Ler<Usuario>().Where(u => u.Ativo).OrderBy(u => u.Nome).Select(u => new { u.Id, u.Nome }), ct).ConfigureAwait(false);
        var comRegra = usuarios.Where(u => Estado(EscopoDoRecurso.Usuario, u.Id.ToString()) is not null)
            .Select(u => new EstadoNoEscopo(EscopoDoRecurso.Usuario, u.Id.ToString(), u.Nome, Estado(EscopoDoRecurso.Usuario, u.Id.ToString()))).ToList();
        var outros = usuarios.Where(u => Estado(EscopoDoRecurso.Usuario, u.Id.ToString()) is null)
            .Select(u => new EstadoNoEscopo(EscopoDoRecurso.Usuario, u.Id.ToString(), u.Nome, null)).ToList();
        var trilha = await Dados.ListarAsync(Dados.Ler<MudancaDeRecurso>().Where(m => m.Chave == chave).OrderByDescending(m => m.Em).Take(50)
            .Select(m => new LinhaDaTrilhaDoRecurso(m.Em, m.PorNome, m.AlvoNome, m.De, m.Para, m.Motivo)), ct).ConfigureAwait(false);
        var pessoas = await PessoasAtivasAsync(ct).ConfigureAwait(false);
        return new DetalheDoRecurso(Linha(d, regras, ultima is null ? null : (ultima.Em, ultima.PorNome), pessoas), ambientes, perfis, comRegra, outros, trilha);
    }

    public async Task<Resultado> MudarAsync(MudancaPedida pedido, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pedido);
        if (!Usuario.Pode(PermissoesDoAcesso.ConfigurarRecursos)) return Resultado.Falha(FraseSoDoMaster, null, MotivoDaFalha.SemPermissao);
        var r = await ExecutarAsync(PermissoesDoAcesso.ConfigurarRecursos, async () =>
        {
            if (CatalogoDeRecursos.Achar(pedido.Chave) is not { } d) throw new RegraVioladaException("Este recurso não existe no sistema.", "chave");
            var alvoNome = await NomeDoAlvoAsync(pedido.Escopo, pedido.Alvo, ct).ConfigureAwait(false);
            var regra = await Dados.PrimeiroAsync(Dados.Consultar<RegraDeRecurso>()
                .Where(x => x.Chave == pedido.Chave && x.Escopo == pedido.Escopo && x.Alvo == pedido.Alvo), ct).ConfigureAwait(false);
            var antes = regra?.Ligado;
            if (antes == pedido.Ligado) throw new RegraVioladaException("Nada mudou: o recurso já estava assim.", "ligado");
            if (pedido.Ligado is { } ligado)
            {
                if (regra is null) Dados.Adicionar(RegraDeRecurso.Criar(pedido.Chave, pedido.Escopo, pedido.Alvo, ligado, Autor, Agora));
                else regra.Mudar(ligado, Autor, Agora);
            }
            else
            {
                Dados.Remover(regra!);
            }

            var mudanca = MudancaDeRecurso.Registrar(pedido.Chave, pedido.Escopo, pedido.Alvo, alvoNome, antes, pedido.Ligado, pedido.Motivo, Autor, Agora);
            Dados.Adicionar(mudanca);
            Auditar("recurso.mudou", nameof(RegraDeRecurso), mudanca.Id, $"{d.Nome} em {alvoNome}: {Estado(antes)} → {Estado(pedido.Ligado)}", mudanca.Motivo);
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
        if (r.Sucesso) cache.Invalidar();
        return r;
    }

    private static string Estado(bool? ligado) => ligado switch { true => "ligado", false => "desligado", null => "herda" };

    private async Task<string> NomeDoAlvoAsync(EscopoDoRecurso escopo, string alvo, CancellationToken ct)
    {
        switch (escopo)
        {
            case EscopoDoRecurso.Ambiente:
                if (!AmbienteDosRecursos.Conhecidos.Any(a => a.Nome == alvo) && alvo != ambiente.Nome) throw new RegraVioladaException("Escolha um ambiente da lista.", "alvo");
                return AmbienteDosRecursos.Rotulo(alvo);
            case EscopoDoRecurso.Perfil when Guid.TryParse(alvo, out var p):
                return "Perfil " + (await Dados.PrimeiroAsync(Dados.Ler<Perfil>().Where(x => x.Id == p).Select(x => x.Nome), ct).ConfigureAwait(false)
                    ?? throw new RegraVioladaException("Este perfil não existe mais.", "alvo"));
            case EscopoDoRecurso.Usuario when Guid.TryParse(alvo, out var u):
                return await Dados.PrimeiroAsync(Dados.Ler<Usuario>().Where(x => x.Id == u).Select(x => x.Nome), ct).ConfigureAwait(false)
                    ?? throw new RegraVioladaException("Este usuário não existe mais.", "alvo");
            default:
                throw new RegraVioladaException("Escolha o ambiente, o perfil ou o usuário.", "alvo");
        }
    }
}

/// <summary>O registro dos recursos: o cache (um por processo), o ambiente e o serviço.</summary>
public static class RegistroDosRecursos
{
    public static IServiceCollection AddRecursos(this IServiceCollection servicos, string ambiente = "Production")
    {
        servicos.TryAddSingleton<CacheDosRecursos>();
        servicos.TryAddSingleton(new AmbienteDosRecursos(ambiente));
        servicos.TryAddScoped<ServicoDeRecursos>();
        servicos.TryAddScoped<IServicoDeRecursos>(sp => sp.GetRequiredService<ServicoDeRecursos>());
        servicos.TryAddScoped<IAdministracaoDeRecursos>(sp => sp.GetRequiredService<ServicoDeRecursos>());
        return servicos;
    }
}
