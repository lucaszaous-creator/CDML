using CDML.Aplicacao.Financeiro;
using CDML.Aplicacao.Financeiro.Servicos;
using CDML.Dominio.Acesso;
using CDML.Dominio.Financeiro;
using CDML.Dominio.Recursos;

namespace CDML.Aplicacao.Recursos;

/// <summary>Os passos de "liberar aos poucos" (v98), do menor alcance para o maior, e o de voltar atrás.</summary>
public enum PassoDaLiberacao
{
    /// <summary>Liga só para quem está na tela (o Master testa antes de todo mundo).</summary>
    SoParaMim = 1,

    /// <summary>Liga para um perfil inteiro (por exemplo, a Recepção).</summary>
    ParaUmPerfil = 2,

    /// <summary>Liga neste ambiente e tira as exceções de perfil e de usuário: vale para todos.</summary>
    ParaTodos = 3,

    /// <summary>Desliga neste ambiente e tira as exceções: ninguém vê. É o "voltar atrás" quando algo dá errado.</summary>
    Recolher = 4,
}

/// <summary>
/// v98 (plano aprovado pelo dono em 30/11/2026, item 4: "liberar aos poucos"). Cada passo só combina as regras que já existem
/// (usuário &gt; perfil &gt; ambiente &gt; padrão, em <see cref="DecisaoDoRecurso"/>); não há regra nova de decisão. Tudo num
/// salvamento só: ou o passo inteiro vale, ou nada muda. Cada regra mexida entra na trilha e na auditoria, com o motivo.
/// </summary>
public sealed partial class ServicoDeRecursos
{
    public async Task<Resultado> LiberarAsync(string chave, PassoDaLiberacao passo, Guid? perfilId, string? motivo, CancellationToken ct = default)
    {
        if (!Usuario.Pode(PermissoesDoAcesso.ConfigurarRecursos)) return Resultado.Falha(FraseSoDoMaster, null, MotivoDaFalha.SemPermissao);
        var r = await ExecutarAsync(PermissoesDoAcesso.ConfigurarRecursos, async () =>
        {
            if (CatalogoDeRecursos.Achar(chave) is not { } d) throw new RegraVioladaException("Este recurso não existe no sistema.", "chave");
            if (!Enum.IsDefined(passo)) throw new RegraVioladaException("Escolha um passo da liberação.", "passo");
            var texto = string.IsNullOrWhiteSpace(motivo) ? MotivoPadrao(passo) : motivo.Trim();
            var regras = await Dados.ListarAsync(Dados.Consultar<RegraDeRecurso>().Where(x => x.Chave == chave), ct).ConfigureAwait(false);
            var mudou = passo switch
            {
                PassoDaLiberacao.SoParaMim => await LigarParaMimAsync(d, regras, texto, ct).ConfigureAwait(false),
                PassoDaLiberacao.ParaUmPerfil => await LigarParaPerfilAsync(d, regras, perfilId, texto, ct).ConfigureAwait(false),
                _ => await AbrirOuRecolherAsync(d, regras, passo == PassoDaLiberacao.ParaTodos, texto, ct).ConfigureAwait(false),
            };
            if (mudou == 0) throw new RegraVioladaException("Nada mudou: o recurso já estava assim.", "passo");
            await Dados.SalvarAsync(ct).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
        if (r.Sucesso) cache.Invalidar();
        return r;
    }

    private static string MotivoPadrao(PassoDaLiberacao passo) => passo switch
    {
        PassoDaLiberacao.SoParaMim => "Liberar aos poucos: só para mim",
        PassoDaLiberacao.ParaUmPerfil => "Liberar aos poucos: para um perfil",
        PassoDaLiberacao.ParaTodos => "Liberar aos poucos: para todos",
        _ => "Recolher: ninguém vê",
    };

    private async Task<int> LigarParaMimAsync(DefinicaoDeRecurso d, IReadOnlyList<RegraDeRecurso> regras, string motivo, CancellationToken ct)
    {
        if (Usuario.Id is not { } eu) throw new RegraVioladaException("Entre com o seu usuário para testar só para você.", "passo");
        var nome = await Dados.PrimeiroAsync(Dados.Ler<Usuario>().Where(u => u.Id == eu).Select(u => u.Nome), ct).ConfigureAwait(false)
            ?? throw new RegraVioladaException("O seu usuário não está no cadastro de usuários: libere para um perfil.", "passo");
        return Aplicar(d, regras, EscopoDoRecurso.Usuario, eu.ToString(), nome, true, motivo);
    }

    private async Task<int> LigarParaPerfilAsync(DefinicaoDeRecurso d, IReadOnlyList<RegraDeRecurso> regras, Guid? perfilId, string motivo, CancellationToken ct)
    {
        if (perfilId is not { } p) throw new RegraVioladaException("Escolha o perfil.", "perfil");
        var nome = await Dados.PrimeiroAsync(Dados.Ler<Perfil>().Where(x => x.Id == p).Select(x => x.Nome), ct).ConfigureAwait(false)
            ?? throw new RegraVioladaException("Este perfil não existe mais.", "perfil");
        return Aplicar(d, regras, EscopoDoRecurso.Perfil, p.ToString(), "Perfil " + nome, true, motivo);
    }

    /// <summary>Para todos (ligar) ou recolher (desligar): o ambiente fica no estado pedido e as exceções de perfil e de usuário saem.</summary>
    private async Task<int> AbrirOuRecolherAsync(DefinicaoDeRecurso d, IReadOnlyList<RegraDeRecurso> regras, bool ligar, string motivo, CancellationToken ct)
    {
        var excecoes = regras.Where(x => x.Escopo != EscopoDoRecurso.Ambiente).ToList();
        var perfis = (await Dados.ListarAsync(Dados.Ler<Perfil>().Select(x => new { x.Id, x.Nome }), ct).ConfigureAwait(false))
            .ToDictionary(x => x.Id.ToString(), x => "Perfil " + x.Nome);
        var usuarios = (await Dados.ListarAsync(Dados.Ler<Usuario>().Select(x => new { x.Id, x.Nome }), ct).ConfigureAwait(false))
            .ToDictionary(x => x.Id.ToString(), x => x.Nome);
        var mudou = 0;
        foreach (var e in excecoes)
        {
            var nome = (e.Escopo == EscopoDoRecurso.Perfil ? perfis : usuarios).GetValueOrDefault(e.Alvo) ?? e.Alvo;
            mudou += Aplicar(d, regras, e.Escopo, e.Alvo, nome, null, motivo);
        }

        // No ambiente, a regra só fica quando difere do padrão do catálogo; igual ao padrão, o ambiente volta a herdar.
        bool? noAmbiente = ligar == d.LigadoPorPadrao ? null : ligar;
        mudou += Aplicar(d, regras, EscopoDoRecurso.Ambiente, ambiente.Nome, AmbienteDosRecursos.Rotulo(ambiente.Nome), noAmbiente, motivo);
        return mudou;
    }

    /// <summary>Põe a regra de um escopo no estado pedido (nulo: herda), com trilha e auditoria. Devolve 1 se mudou, 0 se já estava.</summary>
    private int Aplicar(DefinicaoDeRecurso d, IReadOnlyList<RegraDeRecurso> regras, EscopoDoRecurso escopo, string alvo, string alvoNome, bool? ligado, string motivo)
    {
        var regra = regras.FirstOrDefault(x => x.Escopo == escopo && x.Alvo == alvo);
        var antes = regra?.Ligado;
        if (antes == ligado) return 0;
        if (ligado is { } l)
        {
            if (regra is null) Dados.Adicionar(RegraDeRecurso.Criar(d.Chave, escopo, alvo, l, Autor, Agora));
            else regra.Mudar(l, Autor, Agora);
        }
        else
        {
            Dados.Remover(regra!);
        }

        var mudanca = MudancaDeRecurso.Registrar(d.Chave, escopo, alvo, alvoNome, antes, ligado, motivo, Autor, Agora);
        Dados.Adicionar(mudanca);
        Auditar("recurso.mudou", nameof(RegraDeRecurso), mudanca.Id, $"{d.Nome} em {alvoNome}: {Estado(antes)} → {Estado(ligado)}", mudanca.Motivo);
        return 1;
    }
}
