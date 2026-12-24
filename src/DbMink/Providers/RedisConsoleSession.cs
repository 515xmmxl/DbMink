using System.Text;
using DbMink.Models;
using StackExchange.Redis;

namespace DbMink.Providers;

public sealed class RedisConsoleSession : IRedisConsoleSession
{
    private readonly ConnectionProfile _profile;
    private RedisConnectionHandle _handle;
    private readonly SemaphoreSlim _execGate = new(1, 1);
    private int _currentDb;
    private int _disposed;

    public RedisConsoleSession(ConnectionProfile profile)
    {
        _profile = ViewModels.MainViewModel.CloneForDatabase(profile, profile.Database);
        _currentDb = int.TryParse(profile.Database, out int db) && db >= 0 ? db : 0;
        _handle = new RedisConnectionHandle(_profile, _currentDb);
    }

    public int CurrentDatabase => _currentDb;

    public async Task<RedisCommandReply> ExecuteAsync(IReadOnlyList<byte[]> args, CancellationToken ct)
    {
        if (args is null || args.Count == 0) throw new ArgumentException("命令不能为空。", nameof(args));
        ct.ThrowIfCancellationRequested();
        await _execGate.WaitAsync(ct);
        try
        {
            if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(nameof(RedisConsoleSession));
            var mux = await _handle.GetAsync(ct);
            var db = mux.GetDatabase(_currentDb);
            string command = Encoding.ASCII.GetString(args[0]);
            var values = new object[args.Count - 1];
            for (int i = 1; i < args.Count; i++) values[i - 1] = args[i];

            RedisResult raw;
            try
            {
                raw = await db.ExecuteAsync(command, values).WaitAsync(ct);
            }
            catch (RedisServerException ex)
            {
                return RedisCommandReply.Err(ex.Message);
            }
            catch (RedisTimeoutException ex)
            {
                return RedisCommandReply.Err("执行超时：" + ex.Message);
            }

            var reply = RedisResultMapper.ToReply(raw);
            if (command.Equals("SELECT", StringComparison.OrdinalIgnoreCase) && reply.Kind != RedisReplyKind.Error && args.Count >= 2)
            {
                if (int.TryParse(Encoding.ASCII.GetString(args[1]), out int nextDb) && nextDb >= 0)
                    _currentDb = nextDb;
            }
            return reply;
        }
        finally { _execGate.Release(); }
    }

    public async Task ReconnectToCurrentDatabaseAsync(CancellationToken ct)
    {
        await _execGate.WaitAsync(ct);
        try
        {
            if (Volatile.Read(ref _disposed) != 0) throw new ObjectDisposedException(nameof(RedisConsoleSession));
            var old = _handle;
            _handle = new RedisConnectionHandle(_profile, _currentDb);
            await old.DisposeAsync();
            var mux = await _handle.GetAsync(ct);
            await mux.GetDatabase(_currentDb).PingAsync().WaitAsync(ct);
        }
        finally { _execGate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        await _handle.DisposeAsync().ConfigureAwait(false);
    }
}