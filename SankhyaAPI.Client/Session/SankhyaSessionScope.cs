namespace SankhyaAPI.Client.Session;

/// <summary>
/// Sessão explícita aberta por <see cref="SankhyaSessionScopeExtensions.BeginSessionAsync"/>. O descarte faz o
/// logout, então serve com <c>await using</c>:
/// <code>
/// await using (var escopo = await client.Session.BeginSessionAsync())
/// {
///     // todas as operações usam escopo.Session, uma por vez
/// }
/// </code>
/// </summary>
/// <remarks>
/// O descarte chama <see cref="ISankhyaSession.LogoutAsync"/>, que encerra a sessão explícita do cliente, mesmo
/// que ela já estivesse aberta antes do escopo. Não aninhe escopos no mesmo cliente. Descartar mais de uma vez não
/// faz um segundo logout.
/// </remarks>
public sealed class SankhyaSessionScope : IAsyncDisposable
{
    private readonly ISankhyaSession _owner;
    private int _disposed;

    internal SankhyaSessionScope(ISankhyaSession owner, SankhyaSessionInfo session)
    {
        _owner = owner;
        Session = session;
    }

    /// <summary>A sessão aberta no login.</summary>
    public SankhyaSessionInfo Session { get; }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        await _owner.LogoutAsync();
    }
}

public static class SankhyaSessionScopeExtensions
{
    /// <summary>
    /// Faz o login explícito (<see cref="ISankhyaSession.LoginAsync"/>) e devolve um escopo que faz o logout ao
    /// ser descartado.
    /// </summary>
    public static async Task<SankhyaSessionScope> BeginSessionAsync(this ISankhyaSession session, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        SankhyaSessionInfo info = await session.LoginAsync(cancellationToken);
        return new SankhyaSessionScope(session, info);
    }
}
