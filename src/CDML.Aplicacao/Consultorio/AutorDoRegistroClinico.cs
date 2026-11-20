using CDML.Aplicacao.Financeiro.Dados;
using CDML.Dominio.Acesso;
using CDML.Dominio.Faturamento;
using CDML.Dominio.Recepcao;

namespace CDML.Aplicacao.Consultorio;

/// <summary>
/// Quem assina o registro clínico na tela e na reimpressão (D022/D032, a mesma regra do B50). Antes da v29, receita, alergia,
/// adendo e documentos gravavam o nome do USUÁRIO ("Medico"); o registro não se altera (prontuário é fato), mas a leitura
/// mostra o profissional ligado a esse usuário pela agenda. Sem ligação, ou com nome de usuário repetido (ambíguo), fica o nome
/// gravado, que é o do usuário. Uma consulta por leitura; os registros novos já gravam o nome do profissional e passam iguais.
/// </summary>
public static class AutorDoRegistroClinico
{
    public static async Task<Func<string?, string?>> ResolverAsync(IDadosDoFinanceiro dados, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dados);
        var ligados = await dados.ListarAsync(
            from a in dados.Ler<AgendaDoProfissional>().Where(a => a.UsuarioId != null)
            join u in dados.Ler<Usuario>() on a.UsuarioId equals u.Id
            join p in dados.Ler<ProfissionalDaClinica>() on a.Id equals p.Id
            select new { Usuario = u.Nome, Profissional = p.Nome }, ct).ConfigureAwait(false);
        var mapa = Mapa(ligados.Select(l => (l.Usuario, l.Profissional)));
        return nome => Trocar(mapa, nome);
    }

    /// <summary>Usuário → profissional, só quando o nome do usuário é de uma ligação só e difere do nome do profissional.</summary>
    public static IReadOnlyDictionary<string, string> Mapa(IEnumerable<(string Usuario, string Profissional)> ligados) =>
        ligados.Where(l => !string.Equals(l.Usuario, l.Profissional, StringComparison.Ordinal))
            .GroupBy(l => l.Usuario, StringComparer.Ordinal)
            .Where(g => g.Select(x => x.Profissional).Distinct(StringComparer.Ordinal).Count() == 1)
            .ToDictionary(g => g.Key, g => g.First().Profissional, StringComparer.Ordinal);

    public static string? Trocar(IReadOnlyDictionary<string, string> mapa, string? nome) =>
        nome is not null && mapa.TryGetValue(nome, out var profissional) ? profissional : nome;
}
