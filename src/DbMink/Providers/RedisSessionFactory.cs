using DbMink.Models;

namespace DbMink.Providers;

public sealed class RedisSessionFactory : IRedisSessionFactory
{
    public static RedisSessionFactory SharedInstance { get; } = new();

    private readonly object _sync = new();
    private readonly Dictionary<Guid, IRedisSession> _shared = new();
    private readonly List<(Guid ProfileId, IRedisConsoleSession Session)> _consoles = new();
    private readonly Func<ConnectionProfile, IRedisSession>? _sharedCreator;
    private readonly Func<ConnectionProfile, IRedisConsoleSession>? _consoleCreator;
    private bool _closed;

    public RedisSessionFactory() { }

    public RedisSessionFactory(Func<ConnectionProfile, IRedisSession>? sharedCreator = null, Func<ConnectionProfile, IRedisConsoleSession>? consoleCreator = null)
    {
        _sharedCreator = sharedCreator;
        _consoleCreator = consoleCreator;
    }

    public IRedisSession GetSharedSession(ConnectionProfile profile)
    {
        lock (_sync)
        {
            if (_closed) throw new ObjectDisposedException(nameof(RedisSessionFactory));
            if (_shared.TryGetValue(profile.Id, out var existing)) return existing;
            var session = _sharedCreator?.Invoke(profile) ?? new RedisSession(new RedisConnectionHandle(profile, 0));
            _shared[profile.Id] = session;
            return session;
        }
    }

    public IRedisConsoleSession CreateConsoleSession(ConnectionProfile profile)
    {
        var session = _consoleCreator?.Invoke(profile) ?? new RedisConsoleSession(profile);
        bool rejected;
        lock (_sync)
        {
            rejected = _closed;
            if (!rejected) _consoles.Add((profile.Id, session));
        }
        if (rejected)
        {
            DisposeInBackground(session);
            throw new ObjectDisposedException(nameof(RedisSessionFactory));
        }
        return session;
    }

    public async Task ReleaseConnectionAsync(Guid profileId)
    {
        var toDispose = new List<IAsyncDisposable>();
        lock (_sync)
        {
            if (_shared.Remove(profileId, out var shared)) toDispose.Add(shared);
            for (int i = _consoles.Count - 1; i >= 0; i--)
            {
                if (_consoles[i].ProfileId == profileId)
                {
                    toDispose.Add(_consoles[i].Session);
                    _consoles.RemoveAt(i);
                }
            }
        }
        foreach (var item in toDispose)
        {
            try { await item.DisposeAsync().ConfigureAwait(false); } catch { }
        }
    }

    public async Task CloseAllAsync()
    {
        List<IAsyncDisposable> all;
        lock (_sync)
        {
            _closed = true;
            all = new List<IAsyncDisposable>();
            all.AddRange(_shared.Values);
            all.AddRange(_consoles.Select(c => (IAsyncDisposable)c.Session));
            _shared.Clear();
            _consoles.Clear();
        }
        foreach (var item in all)
        {
            try { await item.DisposeAsync().ConfigureAwait(false); } catch { }
        }
    }

    private static void DisposeInBackground(IAsyncDisposable item)
        => _ = Task.Run(async () => { try { await item.DisposeAsync().ConfigureAwait(false); } catch { } });
}
