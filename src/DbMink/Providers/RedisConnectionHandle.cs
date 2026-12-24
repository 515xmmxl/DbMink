using DbMink.Models;
using StackExchange.Redis;

namespace DbMink.Providers;

internal sealed class RedisConnectionHandle : IAsyncDisposable
{
    private readonly ConnectionProfile _profile;
    private readonly int _initialDb;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SshTunnel? _tunnel;
    private ConnectionMultiplexer? _mux;
    private int _disposed;

    public RedisConnectionHandle(ConnectionProfile profile, int initialDb)
    {
        _profile = MainViewModelClone(profile);
        _initialDb = initialDb;
    }

    private static ConnectionProfile MainViewModelClone(ConnectionProfile profile)
        => ViewModels.MainViewModel.CloneForDatabase(profile, profile.Database);

    public async Task<ConnectionMultiplexer> GetAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(nameof(RedisConnectionHandle));
        if (_mux is not null) return _mux;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(nameof(RedisConnectionHandle));
            if (_mux is not null) return _mux;
            string? host = null; int? port = null;
            if (_profile.Ssh.Enabled)
            {
                if (_tunnel is not null) { await _tunnel.DisposeAsync().ConfigureAwait(false); _tunnel = null; }
                _tunnel = await SshTunnel.OpenAsync(_profile, ct).ConfigureAwait(false);
                host = _tunnel.LocalHost;
                port = _tunnel.LocalPort;
            }
            var options = RedisOptionsBuilder.Build(_profile, _initialDb, host, port);
            _mux = await ConnectionMultiplexer.ConnectAsync(options).WaitAsync(ct).ConfigureAwait(false);
            return _mux;
        }
        catch
        {
            if (_mux is not null) { await DisposeSafeAsync(_mux).ConfigureAwait(false); _mux = null; }
            if (_tunnel is not null) { await _tunnel.DisposeAsync().ConfigureAwait(false); _tunnel = null; }
            throw;
        }
        finally { _gate.Release(); }
    }

    public void InvalidateMultiplexer()
    {
        var old = Interlocked.Exchange(ref _mux, null);
        if (old is not null) _ = Task.Run(() => DisposeSafeAsync(old));
    }

    private static async Task DisposeSafeAsync(ConnectionMultiplexer mux)
    {
        try { await mux.DisposeAsync().ConfigureAwait(false); } catch { try { mux.Dispose(); } catch { } }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_mux is not null) { await DisposeSafeAsync(_mux).ConfigureAwait(false); _mux = null; }
            if (_tunnel is not null) { await _tunnel.DisposeAsync().ConfigureAwait(false); _tunnel = null; }
        }
        finally { _gate.Release(); }
    }
}