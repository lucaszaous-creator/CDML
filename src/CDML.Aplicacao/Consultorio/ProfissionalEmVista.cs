using System.Collections.Concurrent;
using CDML.Aplicacao.Financeiro.Dados;
using CDML.Aplicacao.Portas;
using CDML.Dominio.Faturamento;
using CDML.Dominio.Recepcao;

namespace CDML.Aplicacao.Consultorio;

/// <summary>
/// De quem é o consultório que a tela mostra. <see cref="Todos"/>: todos os profissionais (só quem pode ver todos).
/// <see cref="ProfissionalId"/>: um profissional. Os dois vazios: o usuário não é profissional e não pode ver todos (a tela diz
/// "não está ligado a um profissional"). <see cref="Eu"/>: o profissional ligado ao usuário, quando há (só ele atende).
/// </summary>
public sealed record EmVista(bool Todos, Guid? ProfissionalId, string? Nome, Guid? Eu)
{
    public bool Nenhum => !Todos && ProfissionalId is null;

    /// <summary>A linha deste profissional é do usuário (só assim ele atende, escreve e emite).</summary>
    public bool EhDoUsuario(Guid profissionalId) => Eu == profissionalId;
}

/// <summary>Um profissional que pode ser escolhido no seletor "Profissional".</summary>
public sealed record ProfissionalParaVer(Guid Id, string Nome);

/// <summary>O seletor das telas do consultório: se aparece, quem está escolhido e a lista.</summary>
/// <param name="ProfissionalId">Nulo com <paramref name="Todos"/>: todos os profissionais.</param>
public sealed record VisaoDoConsultorio(bool PodeVerTodos, bool Todos, Guid? ProfissionalId, IReadOnlyList<ProfissionalParaVer> Profissionais);

/// <summary>
/// A regra única de "de quem é o consultório na tela" (decisão do dono, 19/11/2026: o Master vê tudo, mesmo sem ser
/// profissional). Sem <see cref="PermissoesDoConsultorio.VerTodos"/>, é o profissional ligado ao usuário, como sempre. Com
/// ela, é o escolhido no seletor; sem escolha, o próprio (se for profissional) ou todos. A escolha é uma preferência da tela,
/// por usuário, guardada na memória do servidor (volta a "o próprio ou todos" quando o servidor reinicia); não é dado da clínica.
/// </summary>
public static class ProfissionalEmVista
{
    private static readonly ConcurrentDictionary<Guid, Guid> Escolhas = new();

    /// <summary>Nulo escolhe "todos".</summary>
    public static void Escolher(Guid usuarioId, Guid? profissionalId) => Escolhas[usuarioId] = profissionalId ?? Guid.Empty;

    public static async Task<(Guid Id, string Nome)?> DoUsuarioAsync(IDadosDoFinanceiro dados, IUsuarioAtual usuario, CancellationToken ct)
    {
        if (usuario.Id is not { } eu) return null;

        // D042: o Master e o Gerente nunca são "o profissional" (GestaoNaoAssina), nem com ligação antiga gravada: as linhas não
        // são deles, e a tela mostra Chamar e Atender desabilitados com o motivo, em vez de ativos e mudos.
        if (await dados.ExisteAsync(CDML.Aplicacao.Acesso.GestaoNaoAssina.UsuariosDaGestao(dados).Where(g => g == eu), ct).ConfigureAwait(false)) return null;
        var achado = await dados.PrimeiroAsync(
            from a in dados.Ler<AgendaDoProfissional>().Where(a => a.UsuarioId == eu)
            join p in dados.Ler<ProfissionalDaClinica>() on a.Id equals p.Id
            select new { p.Id, p.Nome }, ct).ConfigureAwait(false);
        return achado is null ? null : (achado.Id, achado.Nome);
    }

    public static async Task<EmVista> ResolverAsync(IDadosDoFinanceiro dados, IUsuarioAtual usuario, CancellationToken ct)
    {
        var eu = await DoUsuarioAsync(dados, usuario, ct).ConfigureAwait(false);
        if (!usuario.Pode(PermissoesDoConsultorio.VerTodos))
        {
            return eu is { } p ? new EmVista(false, p.Id, p.Nome, p.Id) : new EmVista(false, null, null, null);
        }

        if (usuario.Id is { } u && Escolhas.TryGetValue(u, out var escolha))
        {
            if (escolha == Guid.Empty) return new EmVista(true, null, null, eu?.Id);
            var nome = await dados.PrimeiroAsync(dados.Ler<ProfissionalDaClinica>().Where(x => x.Id == escolha).Select(x => x.Nome), ct).ConfigureAwait(false);
            if (nome is not null) return new EmVista(false, escolha, nome, eu?.Id);
        }

        return eu is { } meu ? new EmVista(false, meu.Id, meu.Nome, meu.Id) : new EmVista(true, null, null, null);
    }
}

public interface IVisaoDoConsultorio
{
    Task<VisaoDoConsultorio> LerAsync(CancellationToken ct = default);

    /// <summary>Nulo escolhe "todos". Sem a permissão de ver todos, não faz nada.</summary>
    Task EscolherAsync(Guid? profissionalId, CancellationToken ct = default);
}

/// <summary>O seletor "Profissional" das telas do consultório, sobre a regra de <see cref="ProfissionalEmVista"/>.</summary>
public sealed class ServicoDaVisaoDoConsultorio(IDadosDoFinanceiro dados, IUsuarioAtual usuario) : IVisaoDoConsultorio
{
    public async Task<VisaoDoConsultorio> LerAsync(CancellationToken ct = default)
    {
        var vista = await ProfissionalEmVista.ResolverAsync(dados, usuario, ct).ConfigureAwait(false);
        if (!usuario.Pode(PermissoesDoConsultorio.VerTodos)) return new VisaoDoConsultorio(false, false, vista.ProfissionalId, []);
        var lista = await dados.ListarAsync(
            from a in dados.Ler<AgendaDoProfissional>()
            join p in dados.Ler<ProfissionalDaClinica>() on a.Id equals p.Id
            orderby p.Nome
            select new ProfissionalParaVer(p.Id, p.Nome), ct).ConfigureAwait(false);
        return new VisaoDoConsultorio(true, vista.Todos, vista.ProfissionalId, lista);
    }

    public Task EscolherAsync(Guid? profissionalId, CancellationToken ct = default)
    {
        if (usuario.Pode(PermissoesDoConsultorio.VerTodos) && usuario.Id is { } u) ProfissionalEmVista.Escolher(u, profissionalId);
        return Task.CompletedTask;
    }
}
