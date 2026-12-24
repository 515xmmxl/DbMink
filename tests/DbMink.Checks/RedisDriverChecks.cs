using System.Linq;
using DbMink.Models;
using DbMink.Providers;
using StackExchange.Redis;

namespace DbMink.Checks;

internal static class RedisDriverChecks
{
    public static void Run(Action<bool, string> check)
    {
        // 1. RedisResult -> 领域回复树映射（真实客户端类型构造，不依赖服务器）
        var rSimple = RedisResultMapper.ToReply(RedisResult.Create((RedisValue)"OK", ResultType.SimpleString));
        check(rSimple.Kind == RedisReplyKind.Text && rSimple.Text == "OK", "RedisResult SimpleString maps to text reply");
        var rBulk = RedisResultMapper.ToReply(RedisResult.Create((RedisValue)"你好 Redis", ResultType.BulkString));
        check(rBulk.Kind == RedisReplyKind.Text && rBulk.Text == "你好 Redis", "RedisResult BulkString maps UTF-8 content");
        var rInt = RedisResultMapper.ToReply(RedisResult.Create((RedisValue)123, ResultType.Integer));
        check(rInt.Kind == RedisReplyKind.Integer && rInt.Integer == 123, "RedisResult Integer maps numeric value");
        var rNil = RedisResultMapper.ToReply(RedisResult.Create(RedisValue.Null, ResultType.BulkString));
        check(rNil.Kind == RedisReplyKind.Nil, "RedisResult Null maps nil reply");
        var rErr = RedisResultMapper.ToReply(RedisResult.Create((RedisValue)"WRONGTYPE bad op", ResultType.Error));
        check(rErr.Kind == RedisReplyKind.Error && rErr.Text!.Contains("WRONGTYPE"), "RedisResult Error maps error reply without throwing");
        var rArr = RedisResultMapper.ToReply(RedisResult.Create(new[] { RedisResult.Create((RedisValue)"a", ResultType.BulkString), RedisResult.Create((RedisValue)7, ResultType.Integer), RedisResult.Create(RedisValue.Null, ResultType.BulkString) }, ResultType.Array));
        check(rArr.Kind == RedisReplyKind.Array && rArr.Items!.Count == 3 && rArr.Items[1].Integer == 7 && rArr.Items[2].Kind == RedisReplyKind.Nil,
            "RedisResult Array maps nested items recursively");

        // 2. ConfigurationOptions 组装（ACL、SSL SNI、RESP2、SSH 转发端点与真实主机名分离）
        var direct = new ConnectionProfile { Kind = DatabaseKind.Redis, Host = "cache.example.com", Port = 6380, Username = "app", Password = "pw", Ssl = true, Timeout = 9, Database = "2" };
        var opt1 = RedisOptionsBuilder.Build(direct, initialDatabase: 2);
        check(opt1.EndPoints.Count == 1 && opt1.EndPoints[0].ToString()!.Contains("cache.example.com:6380")
            && opt1.Ssl == true && opt1.SslHost == "cache.example.com"
            && opt1.User == "app" && opt1.Password == "pw"
            && opt1.Protocol == RedisProtocol.Resp2
            && opt1.DefaultDatabase == 2 && opt1.ConnectTimeout == 9000 && opt1.AsyncTimeout >= 9000,
            "direct Redis options include endpoint ACL SSL SNI RESP2 and database");
        var optSsh = RedisOptionsBuilder.Build(direct, initialDatabase: 0, endpointHost: "127.0.0.1", endpointPort: 55432);
        check(optSsh.EndPoints[0].ToString()!.Contains("127.0.0.1:55432") && optSsh.SslHost == "cache.example.com",
            "SSH forwarded endpoint keeps original SslHost for certificate verification");
        var legacyPwd = new ConnectionProfile { Kind = DatabaseKind.Redis, Username = "  ", Password = "onlypass" };
        var optOld = RedisOptionsBuilder.Build(legacyPwd, initialDatabase: 0);
        check(optOld.User is null && optOld.Password == "onlypass", "blank ACL username omits user for password-only Redis AUTH");

        // 3. SCAN 收集器边界：正常凑页、游标归零结束、稀疏匹配批次上限防死循环
        var pages = new Dictionary<string, (IReadOnlyList<int> Items, string Next)>
        {
            ["0"] = (new[] { 1, 2 }, "5"),
            ["5"] = (new[] { 3 }, "0")
        };
        var collected = RedisScanCollector.CollectAsync<int>("0", 5, 32, c => Task.FromResult(pages[c]), CancellationToken.None).GetAwaiter().GetResult();
        check(collected.Items.SequenceEqual(new[] { 1, 2, 3 }) && collected.NextCursor == "0" && !collected.HasMore && collected.Batches == 2,
            "scan collector walks cursor to zero without losing items");

        int calls = 0;
        var sparse = RedisScanCollector.CollectAsync<int>("0", 100, 32, c =>
        {
            calls++;
            return Task.FromResult(((IReadOnlyList<int>)Array.Empty<int>(), (c == "0" ? 1 : int.Parse(c) + 1).ToString()));
        }, CancellationToken.None).GetAwaiter().GetResult();
        check(calls == 32 && sparse.Batches == 32 && sparse.HasMore && sparse.NextCursor != "0",
            "sparse match scan stops at max batches without infinite loop and keeps cursor");

        var neverStopsCursor = RedisScanCollector.CollectAsync<int>("0", 3, 32, c => Task.FromResult(((IReadOnlyList<int>)new[] { 9, 8 }, "123")), CancellationToken.None).GetAwaiter().GetResult();
        check(neverStopsCursor.Items.Count == 4 && neverStopsCursor.HasMore && neverStopsCursor.Batches == 2,
            "collector stops once page size reached without dropping fetched items");

        // 4. 工厂缓存、独占创建、释放与全部关闭（注入假会话替身，不联网）
        var factory = new RedisSessionFactory(
            p => new FakeSessionHandle("shared-" + Guid.NewGuid().ToString("N")[..6]),
            p => new FakeConsoleHandle("console-" + Guid.NewGuid().ToString("N")[..6]));
        var profileA = new ConnectionProfile { Kind = DatabaseKind.Redis, Database = "0" };
        var cloneA1 = MainViewModel_Clone(profileA, "1");
        var s1 = factory.GetSharedSession(profileA);
        var s2 = factory.GetSharedSession(cloneA1);
        check(ReferenceEquals(s1, s2), "shared session factory reuses one session per connection profile id across databases");
        factory.ReleaseConnectionAsync(profileA.Id).GetAwaiter().GetResult();
        check(((FakeSessionHandle)s1).Disposed, "release connection disposes cached shared session");
        var s3 = factory.GetSharedSession(profileA);
        check(!ReferenceEquals(s1, s3) && !((FakeSessionHandle)s3).Disposed, "shared session recreated after release");
        var c1 = factory.CreateConsoleSession(profileA);
        var c2 = factory.CreateConsoleSession(profileA);
        check(!ReferenceEquals(c1, c2), "console session factory creates dedicated session per call");
        factory.CloseAllAsync().GetAwaiter().GetResult();
        check(((FakeSessionHandle)s3).Disposed && ((FakeConsoleHandle)c1).Disposed && ((FakeConsoleHandle)c2).Disposed,
            "close all disposes cached shared and tracked console sessions");

        // 5. SSH 指纹算法一致性
        var keyBytes = new byte[] { 1, 2, 3, 4, 5 };
        check(SshTunnel.Fingerprint(keyBytes) == SshDbProvider.Fingerprint(keyBytes) && SshTunnel.Fingerprint(keyBytes).StartsWith("SHA256:"),
            "shared SshTunnel fingerprint matches existing SshDbProvider SHA256 format");
    }

    private static ConnectionProfile MainViewModel_Clone(ConnectionProfile p, string database)
        => DbMink.ViewModels.MainViewModel.CloneForDatabase(p, database);

    private sealed class FakeSessionHandle(string tag) : IRedisSession
    {
        public string Tag => tag;
        public bool Disposed { get; private set; }
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
        public Task TestAsync(CancellationToken ct) => Task.CompletedTask;
        public Task<int> GetDatabaseCountAsync(CancellationToken ct) => Task.FromResult(16);
        public Task<RedisKeyScanPage> ScanKeysAsync(int db, string pattern, string cursor, int count, RedisKeyKind? kindFilter, CancellationToken ct) => Task.FromResult(new RedisKeyScanPage([], "0", false, 0));
        public Task<RedisKeyMeta?> GetKeyMetaAsync(int db, byte[] key, CancellationToken ct) => Task.FromResult<RedisKeyMeta?>(null);
        public Task<byte[]?> GetStringAsync(int db, byte[] key, CancellationToken ct) => Task.FromResult<byte[]?>(null);
        public Task<RedisWriteResult> SetStringAsync(int db, byte[] key, byte[] value, RedisExpiryMode expiryMode, int seconds, bool onlyIfExists, CancellationToken ct) => Task.FromResult(RedisWriteResult.Ok());
        public Task<RedisHashPage> ScanHashAsync(int db, byte[] key, string cursor, int count, string fieldPattern, CancellationToken ct) => Task.FromResult(new RedisHashPage([], "0", false, 0));
        public Task<RedisWriteResult> PutHashFieldAsync(int db, byte[] key, byte[] field, byte[] value, bool isNew, CancellationToken ct) => Task.FromResult(RedisWriteResult.Ok());
        public Task<RedisWriteResult> DeleteHashFieldAsync(int db, byte[] key, byte[] field, CancellationToken ct) => Task.FromResult(RedisWriteResult.Ok());
        public Task<RedisListPage> GetListPageAsync(int db, byte[] key, long offset, int count, CancellationToken ct) => Task.FromResult(new RedisListPage([], offset, 0, false));
        public Task<RedisWriteResult> SetListAtAsync(int db, byte[] key, long index, byte[] value, CancellationToken ct) => Task.FromResult(RedisWriteResult.Ok());
        public Task<RedisWriteResult> InsertListAtAsync(int db, byte[] key, long index, byte[] value, bool append, CancellationToken ct) => Task.FromResult(RedisWriteResult.Ok());
        public Task<RedisWriteResult> RemoveListAtAsync(int db, byte[] key, long index, CancellationToken ct) => Task.FromResult(RedisWriteResult.Ok());
        public Task<RedisSetPage> ScanSetAsync(int db, byte[] key, string cursor, int count, CancellationToken ct) => Task.FromResult(new RedisSetPage([], "0", false));
        public Task<RedisWriteResult> AddSetMemberAsync(int db, byte[] key, byte[] member, bool onlyNew, CancellationToken ct) => Task.FromResult(RedisWriteResult.Ok());
        public Task<RedisWriteResult> RemoveSetMemberAsync(int db, byte[] key, byte[] member, CancellationToken ct) => Task.FromResult(RedisWriteResult.Ok());
        public Task<RedisZSetPage> GetZSetPageAsync(int db, byte[] key, long offset, int count, CancellationToken ct) => Task.FromResult(new RedisZSetPage([], offset, 0, false));
        public Task<RedisWriteResult> UpsertZSetMemberAsync(int db, byte[] key, byte[] member, double score, bool onlyNew, CancellationToken ct) => Task.FromResult(RedisWriteResult.Ok());
        public Task<RedisWriteResult> RemoveZSetMemberAsync(int db, byte[] key, byte[] member, CancellationToken ct) => Task.FromResult(RedisWriteResult.Ok());
        public Task<bool> CreateKeyAtomicAsync(int db, RedisKeyKind kind, byte[] key, byte[]? stringValue, IReadOnlyList<KeyValuePair<byte[], byte[]>>? hashFields, IReadOnlyList<byte[]>? listItems, IReadOnlyList<byte[]>? setMembers, IReadOnlyList<KeyValuePair<byte[], double>>? zItems, int? ttlSeconds, CancellationToken ct) => Task.FromResult(true);
        public Task<RedisWriteResult> RenameKeyAsync(int db, byte[] oldKey, byte[] newKey, bool overwrite, CancellationToken ct) => Task.FromResult(RedisWriteResult.Ok());
        public Task<RedisWriteResult> DeleteKeyAsync(int db, byte[] key, CancellationToken ct) => Task.FromResult(RedisWriteResult.Ok());
        public Task<bool> SetExpiryAsync(int db, byte[] key, RedisExpiryMode mode, int seconds, CancellationToken ct) => Task.FromResult(true);
    }

    private sealed class FakeConsoleHandle(string tag) : IRedisConsoleSession
    {
        public string Tag => tag;
        public bool Disposed { get; private set; }
        public int CurrentDatabase => 0;
        public Task<RedisCommandReply> ExecuteAsync(IReadOnlyList<byte[]> args, CancellationToken ct) => Task.FromResult(RedisCommandReply.Simple("OK"));
        public Task ReconnectToCurrentDatabaseAsync(CancellationToken ct) => Task.CompletedTask;
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }
}
