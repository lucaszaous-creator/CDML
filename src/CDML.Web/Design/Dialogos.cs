namespace CDML.Web.Design;

/// <summary>Uma pergunta de confirmação em espera de resposta.</summary>
public sealed record PerguntaDeConfirmacao(string Titulo, string Texto, string Confirmar, bool Perigo, TaskCompletionSource<bool> Resposta);

/// <summary>
/// Diálogo de confirmação em HTML (nunca a caixa do navegador). Um por conexão. A tela pergunta e espera:
/// <c>if (!await dialogos.ConfirmarAsync(...)) return;</c>. Cancelar é "não", nunca uma resposta vazia.
/// </summary>
public sealed class Dialogos
{
    public PerguntaDeConfirmacao? Atual { get; private set; }

    public event Action? Mudou;

    public Task<bool> ConfirmarAsync(string titulo, string texto, string confirmar = "Confirmar", bool perigo = false)
    {
        Atual?.Resposta.TrySetResult(false);
        var p = new PerguntaDeConfirmacao(titulo, texto, confirmar, perigo, new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
        Atual = p;
        Mudou?.Invoke();
        return p.Resposta.Task;
    }

    public void Responder(bool sim)
    {
        var p = Atual;
        Atual = null;
        Mudou?.Invoke();
        p?.Resposta.TrySetResult(sim);
    }
}

/// <summary>Uma notificação passageira (ex.: "Recebimento registrado"), com desfazer quando a ação permite.</summary>
/// <param name="Prazo">Quanto tempo ela fica na tela (e o "Desfazer" com ela). Nulo no erro: fica até a pessoa fechar.</param>
public sealed record Notificacao(Guid Id, string Texto, string Tipo, Func<Task>? Desfazer, TimeSpan? Prazo = null);

/// <summary>
/// Avisos passageiros depois de uma ação. Um por conexão. O que pede ação NÃO vai aqui: vai para a tela e para Pendências.
/// O de sucesso sai sozinho depois de <see cref="Prazo"/> (é o prazo do "Desfazer" que a linha fina mostra); parado
/// enquanto o mouse ou o foco estão nele (Pausar/Retomar), para ninguém perder o desfazer lendo. O de erro não sai sozinho.
/// Ficam à vista no máximo <see cref="MaximoVisiveis"/>, os mais novos; ao passar disso, o sucesso mais velho sai.
/// </summary>
public sealed class Notificacoes : IDisposable
{
    /// <summary>O tempo do aviso de sucesso na tela e do "Desfazer" (catálogo E1: 5 s).</summary>
    public static readonly TimeSpan Prazo = TimeSpan.FromSeconds(5);

    /// <summary>Quantos avisos aparecem empilhados ao mesmo tempo (catálogo O2).</summary>
    public const int MaximoVisiveis = 3;

    private readonly object _trava = new();
    private readonly List<Notificacao> _itens = [];
    private readonly Dictionary<Guid, Contagem> _contagens = [];
    private readonly TimeProvider _relogio;

    public Notificacoes() : this(TimeProvider.System) { }

    public Notificacoes(TimeProvider relogio) => _relogio = relogio;

    public IReadOnlyList<Notificacao> Itens { get { lock (_trava) return _itens.ToList(); } }

    /// <summary>As que a tela desenha: as <see cref="MaximoVisiveis"/> mais novas, a mais velha em cima.</summary>
    public IReadOnlyList<Notificacao> Visiveis { get { lock (_trava) return _itens.TakeLast(MaximoVisiveis).ToList(); } }

    public event Action? Mudou;

    public void Sucesso(string texto, Func<Task>? desfazer = null) => Adicionar(new(Guid.NewGuid(), texto, "sucesso", desfazer, Prazo));

    public void Erro(string texto) => Adicionar(new(Guid.NewGuid(), texto, "erro", null));

    public void Remover(Guid id)
    {
        lock (_trava)
        {
            _itens.RemoveAll(n => n.Id == id);
            if (_contagens.Remove(id, out var c)) c.Timer.Dispose();
        }
        Mudou?.Invoke();
    }

    /// <summary>O mouse ou o foco estão no aviso: o prazo para (a linha fina também, pelo CSS).</summary>
    public void Pausar(Guid id)
    {
        lock (_trava)
        {
            if (!_contagens.TryGetValue(id, out var c) || c.Pausada) return;
            c.Restante -= _relogio.GetUtcNow() - c.Inicio;
            if (c.Restante < TimeSpan.Zero) c.Restante = TimeSpan.Zero;
            c.Pausada = true;
            c.Timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>O mouse e o foco saíram: o prazo continua de onde parou.</summary>
    public void Retomar(Guid id)
    {
        lock (_trava)
        {
            if (!_contagens.TryGetValue(id, out var c) || !c.Pausada) return;
            c.Pausada = false;
            c.Inicio = _relogio.GetUtcNow();
            c.Timer.Change(c.Restante, Timeout.InfiniteTimeSpan);
        }
    }

    private void Adicionar(Notificacao n)
    {
        lock (_trava)
        {
            // D051: o mesmo erro, com o mesmo texto, já está na tela (o erro fica até a pessoa fechar): não empilha outro igual.
            if (n.Prazo is null && _itens.Any(x => x.Prazo is null && x.Tipo == n.Tipo && x.Texto == n.Texto)) return;
            _itens.Add(n);
            if (n.Prazo is { } prazo)
                _contagens[n.Id] = new Contagem(_relogio.CreateTimer(_ => Remover(n.Id), null, prazo, Timeout.InfiniteTimeSpan), _relogio.GetUtcNow(), prazo);
            // Passou do máximo: o sucesso mais velho sai (o erro fica até a pessoa fechar).
            while (_itens.Count > MaximoVisiveis && _itens.FirstOrDefault(x => x.Prazo is not null && x.Id != n.Id) is { } velho)
            {
                _itens.Remove(velho);
                if (_contagens.Remove(velho.Id, out var c)) c.Timer.Dispose();
            }
        }
        Mudou?.Invoke();
    }

    public void Dispose()
    {
        lock (_trava)
        {
            foreach (var c in _contagens.Values) c.Timer.Dispose();
            _contagens.Clear();
        }
    }

    private sealed class Contagem(ITimer timer, DateTimeOffset inicio, TimeSpan restante)
    {
        public ITimer Timer { get; } = timer;
        public DateTimeOffset Inicio { get; set; } = inicio;
        public TimeSpan Restante { get; set; } = restante;
        public bool Pausada { get; set; }
    }
}
