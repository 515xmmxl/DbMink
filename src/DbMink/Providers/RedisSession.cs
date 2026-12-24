using System.Globalization;
using System.Text;
using DbMink.Services;
using StackExchange.Redis;

namespace DbMink.Providers;

public sealed class RedisSession : IRedisSession
{
    private readonly RedisConnectionHandle _handle;
    private int? _majorVersion;

    internal RedisSession(RedisConnectionHandle handle) => _handle = handle;
    public RedisSession(Models.ConnectionProfile profile) => _handle = new RedisConnectionHandle(profile, 0);

    private static string Inv(long v) => v.ToString(CultureInfo.InvariantCulture);
    private static string Inv(int v) => v.ToString(CultureInfo.InvariantCulture);

    private static void ValidateDb(int db) { if (db < 0) throw new ArgumentOutOfRangeException(nameof(db)); }
    private static void ValidateCount(int count) { if (count < 1 || count > 500) throw new ArgumentOutOfRangeException(nameof(count)); }
    private static void ValidateTtl(RedisExpiryMode mode, int seconds)
    {
        if (mode == RedisExpiryMode.ExpireAfter && seconds < 1)
            throw new ArgumentException("请输入大于等于 1 的整数秒数。", nameof(seconds));
    }

    private async Task<IDatabase> DbAsync(int db, CancellationToken ct)
    {
        ValidateDb(db);
        var mux = await _handle.GetAsync(ct);
        return mux.GetDatabase(db);
    }

    private static async Task<long> RunLuaAsync(IDatabase d, string script, byte[] key, RedisValue[] values, CancellationToken ct)
    {
        var result = await d.ScriptEvaluateAsync(script, new RedisKey[] { key }, values, CommandFlags.None).WaitAsync(ct);
        return RedisResultMapper.ToInt64(result);
    }

    public async Task TestAsync(CancellationToken ct)
    {
        var mux = await _handle.GetAsync(ct);
        await mux.GetDatabase(0).PingAsync().WaitAsync(ct);
    }

    public async Task<int> GetDatabaseCountAsync(CancellationToken ct)
    {
        try
        {
            var d = await DbAsync(0, ct);
            var res = await d.ExecuteAsync("CONFIG", new object[] { "GET", "databases" }).WaitAsync(ct);
            var arr = RedisResultMapper.ToArray(res);
            if (arr.Length >= 2 && int.TryParse(RedisResultMapper.ToStringValue(arr[1]), out int n) && n > 0) return n;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { }
        return 16;
    }

    private async Task<int> MajorVersionAsync(IDatabase d, CancellationToken ct)
    {
        if (_majorVersion is { } cached) return cached;
        int major = 6;
        try
        {
            var info = await d.ExecuteAsync("INFO", new object[] { "server" }).WaitAsync(ct);
            foreach (var rawLine in RedisResultMapper.ToStringValue(info).Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.StartsWith("redis_version:", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = line["redis_version:".Length..].Trim().Split('.');
                    if (parts.Length > 0 && int.TryParse(parts[0], out int m)) major = m;
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { }
        _majorVersion = major;
        return major;
    }

    public static string RawTypeName(RedisKeyKind kind) => kind switch
    {
        RedisKeyKind.String => "string",
        RedisKeyKind.Hash => "hash",
        RedisKeyKind.List => "list",
        RedisKeyKind.Set => "set",
        RedisKeyKind.SortedSet => "zset",
        RedisKeyKind.Stream => "stream",
        _ => "unknown"
    };

    private static (RedisKeyKind Kind, string Raw) ParseTypeName(string raw) => raw.ToLowerInvariant() switch
    {
        "string" => (RedisKeyKind.String, "string"),
        "hash" => (RedisKeyKind.Hash, "hash"),
        "list" => (RedisKeyKind.List, "list"),
        "set" => (RedisKeyKind.Set, "set"),
        "zset" => (RedisKeyKind.SortedSet, "zset"),
        "stream" => (RedisKeyKind.Stream, "stream"),
        var other => (RedisKeyKind.Other, other)
    };

    private static string TypeEnumName(RedisType t) => t switch
    {
        RedisType.String => "string",
        RedisType.Hash => "hash",
        RedisType.List => "list",
        RedisType.Set => "set",
        RedisType.SortedSet => "zset",
        RedisType.Stream => "stream",
        RedisType.None => "none",
        _ => t.ToString().ToLowerInvariant()
    };

    private static string TypeFilterArg(RedisKeyKind kind) => RawTypeName(kind);

    public async Task<RedisKeyScanPage> ScanKeysAsync(int db, string pattern, string cursor, int count, RedisKeyKind? kindFilter, CancellationToken ct)
    {
        ValidateCount(count);
        var d = await DbAsync(db, ct);
        var match = Encoding.UTF8.GetBytes(string.IsNullOrEmpty(pattern) ? "*" : pattern);
        bool serverType = kindFilter.HasValue && await MajorVersionAsync(d, ct) >= 6;
        string? typeArg = serverType ? TypeFilterArg(kindFilter!.Value) : null;

        var result = await RedisScanCollector.CollectAsync<byte[]>(cursor, count, 32, async c =>
        {
            var args = new List<object> { c, "MATCH", match, "COUNT", 200 };
            if (typeArg is not null) { args.Add("TYPE"); args.Add(typeArg); }
            var res = await d.ExecuteAsync("SCAN", args.ToArray()).WaitAsync(ct);
            var outer = RedisResultMapper.ToArray(res);
            if (outer.Length < 2) return ((IReadOnlyList<byte[]>)Array.Empty<byte[]>(), "0");
            string next = RedisResultMapper.ToStringValue(outer[0]);
            var keys = new List<byte[]>();
            foreach (var item in RedisResultMapper.ToArray(outer[1])) keys.Add(RedisResultMapper.ToBytes(item));
            return (keys, next);
        }, ct);

        var filtered = new List<KeyValuePair<byte[], string>>(result.Items.Count);
        if (serverType && kindFilter.HasValue)
        {
            string raw = RawTypeName(kindFilter.Value);
            foreach (var key in result.Items) filtered.Add(new(key, raw));
        }
        else
        {
            // 并发塞入多路复用器管道，避免逐个 Key 串行往返
            var types = await Task.WhenAll(result.Items.Select(async key => TypeEnumName(await d.KeyTypeAsync(key).WaitAsync(ct))));
            for (int i = 0; i < result.Items.Count; i++)
            {
                string raw = types[i];
                if (!kindFilter.HasValue || ParseTypeName(raw).Kind == kindFilter.Value)
                    filtered.Add(new(result.Items[i], raw));
            }
        }

        var entries = new List<RedisKeyEntry>(filtered.Count);
        foreach (var kv in filtered)
            entries.Add(new RedisKeyEntry(kv.Key, RedisValueCodec.DecodeText(kv.Key).Text, ParseTypeName(kv.Value).Kind, ParseTypeName(kv.Value).Raw));
        return new RedisKeyScanPage(entries, result.NextCursor, result.HasMore, entries.Count);
    }

    public async Task<RedisKeyMeta?> GetKeyMetaAsync(int db, byte[] key, CancellationToken ct)
        => await GetKeyMetaByDbAsync(await DbAsync(db, ct), key, ct);

    private static async Task<RedisKeyMeta?> GetKeyMetaByDbAsync(IDatabase d, byte[] key, CancellationToken ct)
    {
        var rt = await d.KeyTypeAsync(key).WaitAsync(ct);
        if (rt == RedisType.None) return null;
        string rawName = TypeEnumName(rt);
        var (kind, raw) = ParseTypeName(rawName);
        long ttl = RedisResultMapper.ToInt64(await d.ExecuteAsync("TTL", new object[] { key }).WaitAsync(ct));
        long? length = kind switch
        {
            RedisKeyKind.String => RedisResultMapper.ToInt64(await d.ExecuteAsync("STRLEN", new object[] { key }).WaitAsync(ct)),
            RedisKeyKind.Hash => RedisResultMapper.ToInt64(await d.ExecuteAsync("HLEN", new object[] { key }).WaitAsync(ct)),
            RedisKeyKind.List => RedisResultMapper.ToInt64(await d.ExecuteAsync("LLEN", new object[] { key }).WaitAsync(ct)),
            RedisKeyKind.Set => RedisResultMapper.ToInt64(await d.ExecuteAsync("SCARD", new object[] { key }).WaitAsync(ct)),
            RedisKeyKind.SortedSet => RedisResultMapper.ToInt64(await d.ExecuteAsync("ZCARD", new object[] { key }).WaitAsync(ct)),
            _ => null
        };
        return new RedisKeyMeta(kind, raw, length, ttl);
    }

    public async Task<byte[]?> GetStringAsync(int db, byte[] key, CancellationToken ct)
    {
        var d = await DbAsync(db, ct);
        var value = await d.StringGetAsync(key).WaitAsync(ct);
        return value.IsNull ? null : (byte[])value!;
    }

    public async Task<RedisWriteResult> SetStringAsync(int db, byte[] key, byte[] value, RedisExpiryMode expiryMode, int seconds, bool onlyIfExists, CancellationToken ct)
    {
        ValidateDb(db); ValidateTtl(expiryMode, seconds);
        var d = await DbAsync(db, ct);
        string mode = expiryMode switch { RedisExpiryMode.KeepExisting => "keep", RedisExpiryMode.ExpireAfter => "ex", _ => "persist" };
        long code = await RunLuaAsync(d, RedisScripts.SetString, key, new RedisValue[]
        {
            value, onlyIfExists ? "1" : "0", mode, Inv(seconds)
        }, ct);
        return await FromCodeAsync(d, key, code, ct);
    }

    public async Task<RedisHashPage> ScanHashAsync(int db, byte[] key, string cursor, int count, string fieldPattern, CancellationToken ct)
    {
        ValidateCount(count);
        var d = await DbAsync(db, ct);
        long? total = await TryLengthAsync(d, key, "HLEN", ct);
        var match = Encoding.UTF8.GetBytes(string.IsNullOrEmpty(fieldPattern) ? "*" : fieldPattern);
        var result = await RedisScanCollector.CollectAsync<KeyValuePair<byte[], byte[]>>(cursor, count, 32, async c =>
        {
            var res = await d.ExecuteAsync("HSCAN", new object[] { key, c, "MATCH", match, "COUNT", 200 }).WaitAsync(ct);
            var outer = RedisResultMapper.ToArray(res);
            if (outer.Length < 2) return ((IReadOnlyList<KeyValuePair<byte[], byte[]>>)Array.Empty<KeyValuePair<byte[], byte[]>>(), "0");
            string next = RedisResultMapper.ToStringValue(outer[0]);
            var flat = new List<byte[]>();
            foreach (var item in RedisResultMapper.ToArray(outer[1])) flat.Add(RedisResultMapper.ToBytes(item));
            var pairs = new List<KeyValuePair<byte[], byte[]>>();
            for (int i = 0; i + 1 < flat.Count; i += 2) pairs.Add(new(flat[i], flat[i + 1]));
            return (pairs, next);
        }, ct);
        return new RedisHashPage(result.Items, result.NextCursor, result.HasMore, total);
    }

    private static async Task<long?> TryLengthAsync(IDatabase d, byte[] key, string cmd, CancellationToken ct)
    {
        try
        {
            var res = await d.ExecuteAsync(cmd, new object[] { key }).WaitAsync(ct);
            if (res.IsNull) return null;
            return RedisResultMapper.ToInt64(res);
        }
        catch (RedisServerException) { return null; }
    }

    public async Task<RedisWriteResult> PutHashFieldAsync(int db, byte[] key, byte[] field, byte[] value, bool isNew, CancellationToken ct)
    {
        var d = await DbAsync(db, ct);
        long code = await RunLuaAsync(d, RedisScripts.PutHashField, key, new RedisValue[] { field, value, isNew ? "1" : "0" }, ct);
        return await FromCodeAsync(d, key, code, ct);
    }

    public async Task<RedisWriteResult> DeleteHashFieldAsync(int db, byte[] key, byte[] field, CancellationToken ct)
    {
        var d = await DbAsync(db, ct);
        long code = await RunLuaAsync(d, RedisScripts.DeleteHashField, key, new RedisValue[] { field }, ct);
        return await FromCodeAsync(d, key, code, ct);
    }

    public async Task<RedisListPage> GetListPageAsync(int db, byte[] key, long offset, int count, CancellationToken ct)
    {
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        ValidateCount(count);
        var d = await DbAsync(db, ct);
        long len = RedisResultMapper.ToInt64(await d.ExecuteAsync("LLEN", new object[] { key }).WaitAsync(ct));
        if (offset >= len) return new RedisListPage(Array.Empty<byte[]>(), offset, len, false);
        var res = await d.ExecuteAsync("LRANGE", new object[] { key, offset, offset + count - 1 }).WaitAsync(ct);
        var items = new List<byte[]>();
        foreach (var item in RedisResultMapper.ToArray(res)) items.Add(RedisResultMapper.ToBytes(item));
        return new RedisListPage(items, offset, len, offset + items.Count < len);
    }

    public async Task<RedisWriteResult> SetListAtAsync(int db, byte[] key, long index, byte[] value, CancellationToken ct)
    {
        var d = await DbAsync(db, ct);
        long code = await RunLuaAsync(d, RedisScripts.SetListAt, key, new RedisValue[] { Inv(index), value }, ct);
        return await FromCodeAsync(d, key, code, ct);
    }

    public async Task<RedisWriteResult> InsertListAtAsync(int db, byte[] key, long index, byte[] value, bool append, CancellationToken ct)
    {
        var d = await DbAsync(db, ct);
        long code = await RunLuaAsync(d, RedisScripts.InsertListAt, key, new RedisValue[] { Inv(index), value, append ? "1" : "0" }, ct);
        return await FromCodeAsync(d, key, code, ct);
    }

    public async Task<RedisWriteResult> RemoveListAtAsync(int db, byte[] key, long index, CancellationToken ct)
    {
        var d = await DbAsync(db, ct);
        long code = await RunLuaAsync(d, RedisScripts.RemoveListAt, key, new RedisValue[] { Inv(index) }, ct);
        return await FromCodeAsync(d, key, code, ct);
    }

    public async Task<RedisSetPage> ScanSetAsync(int db, byte[] key, string cursor, int count, CancellationToken ct)
    {
        ValidateCount(count);
        var d = await DbAsync(db, ct);
        var result = await RedisScanCollector.CollectAsync<byte[]>(cursor, count, 32, async c =>
        {
            var res = await d.ExecuteAsync("SSCAN", new object[] { key, c, "COUNT", 200 }).WaitAsync(ct);
            var outer = RedisResultMapper.ToArray(res);
            if (outer.Length < 2) return ((IReadOnlyList<byte[]>)Array.Empty<byte[]>(), "0");
            string next = RedisResultMapper.ToStringValue(outer[0]);
            var members = new List<byte[]>();
            foreach (var item in RedisResultMapper.ToArray(outer[1])) members.Add(RedisResultMapper.ToBytes(item));
            return (members, next);
        }, ct);
        return new RedisSetPage(result.Items, result.NextCursor, result.HasMore);
    }

    public async Task<RedisWriteResult> AddSetMemberAsync(int db, byte[] key, byte[] member, bool onlyNew, CancellationToken ct)
    {
        var d = await DbAsync(db, ct);
        long code = await RunLuaAsync(d, RedisScripts.AddSetMember, key, new RedisValue[] { member, onlyNew ? "1" : "0" }, ct);
        return await FromCodeAsync(d, key, code, ct);
    }

    public async Task<RedisWriteResult> RemoveSetMemberAsync(int db, byte[] key, byte[] member, CancellationToken ct)
    {
        var d = await DbAsync(db, ct);
        long code = await RunLuaAsync(d, RedisScripts.RemoveSetMember, key, new RedisValue[] { member }, ct);
        return await FromCodeAsync(d, key, code, ct);
    }

    public async Task<RedisZSetPage> GetZSetPageAsync(int db, byte[] key, long offset, int count, CancellationToken ct)
    {
        if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
        ValidateCount(count);
        var d = await DbAsync(db, ct);
        long len = RedisResultMapper.ToInt64(await d.ExecuteAsync("ZCARD", new object[] { key }).WaitAsync(ct));
        if (offset >= len) return new RedisZSetPage(Array.Empty<KeyValuePair<byte[], double>>(), offset, len, false);
        var res = await d.ExecuteAsync("ZRANGE", new object[] { key, offset, offset + count - 1, "WITHSCORES" }).WaitAsync(ct);
        var flat = new List<RedisResult>(RedisResultMapper.ToArray(res));
        var pairs = new List<KeyValuePair<byte[], double>>();
        for (int i = 0; i + 1 < flat.Count; i += 2)
        {
            byte[] member = RedisResultMapper.ToBytes(flat[i]);
            double score = double.Parse(RedisResultMapper.ToStringValue(flat[i + 1]), CultureInfo.InvariantCulture);
            pairs.Add(new KeyValuePair<byte[], double>(member, score));
        }
        return new RedisZSetPage(pairs, offset, len, offset + pairs.Count < len);
    }

    public async Task<RedisWriteResult> UpsertZSetMemberAsync(int db, byte[] key, byte[] member, double score, bool onlyNew, CancellationToken ct)
    {
        if (double.IsNaN(score) || double.IsInfinity(score)) throw new ArgumentException("分数必须是有限数值。", nameof(score));
        var d = await DbAsync(db, ct);
        string scoreText = score.ToString("G17", CultureInfo.InvariantCulture);
        long code = await RunLuaAsync(d, RedisScripts.UpsertZSetMember, key, new RedisValue[] { member, scoreText, onlyNew ? "1" : "0" }, ct);
        return await FromCodeAsync(d, key, code, ct);
    }

    public async Task<RedisWriteResult> RemoveZSetMemberAsync(int db, byte[] key, byte[] member, CancellationToken ct)
    {
        var d = await DbAsync(db, ct);
        long code = await RunLuaAsync(d, RedisScripts.RemoveZSetMember, key, new RedisValue[] { member }, ct);
        return await FromCodeAsync(d, key, code, ct);
    }

    public async Task<bool> CreateKeyAtomicAsync(int db, RedisKeyKind kind, byte[] key, byte[]? stringValue, IReadOnlyList<KeyValuePair<byte[], byte[]>>? hashFields, IReadOnlyList<byte[]>? listItems, IReadOnlyList<byte[]>? setMembers, IReadOnlyList<KeyValuePair<byte[], double>>? zItems, int? ttlSeconds, CancellationToken ct)
    {
        if (kind is not (RedisKeyKind.String or RedisKeyKind.Hash or RedisKeyKind.List or RedisKeyKind.Set or RedisKeyKind.SortedSet))
            throw new ArgumentException("仅支持新建五种基础类型的 Key。", nameof(kind));
        if (ttlSeconds is < 1) throw new ArgumentException("请输入大于等于 1 的整数秒数。", nameof(ttlSeconds));
        var values = new List<RedisValue> { KindArg(kind), (ttlSeconds ?? 0).ToString(CultureInfo.InvariantCulture), stringValue ?? Array.Empty<byte>() };
        switch (kind)
        {
            case RedisKeyKind.Hash:
                if (hashFields is null || hashFields.Count == 0) throw new ArgumentException("Hash 初始字段不能为空。", nameof(hashFields));
                foreach (var kv in hashFields) { values.Add(kv.Key); values.Add(kv.Value); }
                break;
            case RedisKeyKind.List:
                if (listItems is null || listItems.Count == 0) throw new ArgumentException("List 初始元素不能为空。", nameof(listItems));
                foreach (var item in listItems) values.Add(item);
                break;
            case RedisKeyKind.Set:
                if (setMembers is null || setMembers.Count == 0) throw new ArgumentException("Set 初始成员不能为空。", nameof(setMembers));
                foreach (var m in setMembers) values.Add(m);
                break;
            case RedisKeyKind.SortedSet:
                if (zItems is null || zItems.Count == 0) throw new ArgumentException("Sorted Set 初始成员不能为空。", nameof(zItems));
                foreach (var kv in zItems) { values.Add(kv.Value.ToString("G17", CultureInfo.InvariantCulture)); values.Add(kv.Key); }
                break;
        }
        var d = await DbAsync(db, ct);
        var res = await d.ScriptEvaluateAsync(RedisScripts.CreateKeyAtomic, new RedisKey[] { key }, values.ToArray(), CommandFlags.None).WaitAsync(ct);
        return RedisResultMapper.ToInt64(res) == 1;
    }

    private static RedisValue KindArg(RedisKeyKind kind) => kind switch
    {
        RedisKeyKind.String => "string",
        RedisKeyKind.Hash => "hash",
        RedisKeyKind.List => "list",
        RedisKeyKind.Set => "set",
        RedisKeyKind.SortedSet => "zset",
        _ => "other"
    };

    public async Task<RedisWriteResult> RenameKeyAsync(int db, byte[] oldKey, byte[] newKey, bool overwrite, CancellationToken ct)
    {
        if (oldKey.AsSpan().SequenceEqual(newKey)) throw new ArgumentException("新名称与原名称相同。", nameof(newKey));
        var d = await DbAsync(db, ct);
        var existing = await GetKeyMetaByDbAsync(d, oldKey, ct);
        if (existing is null) return new RedisWriteResult(RedisKeyWriteStatus.KeyMissing, null, "该 Key 已不存在");
        var target = await GetKeyMetaByDbAsync(d, newKey, ct);
        if (target is not null && !overwrite) return new RedisWriteResult(RedisKeyWriteStatus.KeyAlreadyExists, target, "目标 Key 名称已存在");
        try
        {
            bool renamed = await d.KeyRenameAsync(oldKey, newKey, overwrite ? When.Always : When.NotExists).WaitAsync(ct);
            if (!renamed)
                return new RedisWriteResult(RedisKeyWriteStatus.KeyAlreadyExists, await GetKeyMetaByDbAsync(d, newKey, ct), "目标 Key 名称已存在");
        }
        catch (RedisServerException ex)
        {
            if (ex.Message.Contains("no such key", StringComparison.OrdinalIgnoreCase))
                return new RedisWriteResult(RedisKeyWriteStatus.KeyMissing, null, "该 Key 已不存在");
            throw new InvalidOperationException("重命名失败：" + ex.Message, ex);
        }
        return RedisWriteResult.Ok(await GetKeyMetaByDbAsync(d, newKey, ct));
    }

    public async Task<RedisWriteResult> DeleteKeyAsync(int db, byte[] key, CancellationToken ct)
    {
        var d = await DbAsync(db, ct);
        long code = await RunLuaAsync(d, RedisScripts.DeleteCheckedKey, key, Array.Empty<RedisValue>(), ct);
        if (code == -1) return new RedisWriteResult(RedisKeyWriteStatus.KeyMissing, null, "该 Key 已不存在");
        return new RedisWriteResult(RedisKeyWriteStatus.Success, null);
    }

    public async Task<bool> SetExpiryAsync(int db, byte[] key, RedisExpiryMode mode, int seconds, CancellationToken ct)
    {
        ValidateDb(db); ValidateTtl(mode, seconds);
        var d = await DbAsync(db, ct);
        if (mode == RedisExpiryMode.KeepExisting)
        {
            var ex = await d.ExecuteAsync("EXISTS", new object[] { key }).WaitAsync(ct);
            return !ex.IsNull && RedisResultMapper.ToInt64(ex) > 0;
        }
        string cmd = mode == RedisExpiryMode.Persist ? "PERSIST" : "EXPIRE";
        var args = mode == RedisExpiryMode.Persist ? new object[] { key } : new object[] { key, seconds };
        var res = await d.ExecuteAsync(cmd, args).WaitAsync(ct);
        return !res.IsNull && RedisResultMapper.ToInt64(res) > 0;
    }

    private static async Task<RedisWriteResult> FromCodeAsync(IDatabase d, byte[] key, long code, CancellationToken ct)
    {
        switch (code)
        {
            case > 0:
                return RedisWriteResult.Ok(await GetKeyMetaByDbAsync(d, key, ct));
            case -1:
                return new RedisWriteResult(RedisKeyWriteStatus.KeyMissing, null, "该 Key 已不存在");
            case -2:
                return new RedisWriteResult(RedisKeyWriteStatus.WrongType, await GetKeyMetaByDbAsync(d, key, ct), "键类型已变更");
            case -4:
                return new RedisWriteResult(RedisKeyWriteStatus.KeyAlreadyExists, await GetKeyMetaByDbAsync(d, key, ct), "目标已存在同名内容");
            default:
                return new RedisWriteResult(RedisKeyWriteStatus.InvalidArgument, null, "参数或下标超出有效范围");
        }
    }

    public async ValueTask DisposeAsync() => await _handle.DisposeAsync().ConfigureAwait(false);
}