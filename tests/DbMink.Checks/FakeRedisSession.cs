using System.Text;
using System.Text.RegularExpressions;
using DbMink.Models;
using DbMink.Providers;
using DbMink.Services;
using DbMink.ViewModels;

namespace DbMink.Checks;

internal sealed class FakeRedisEntry
{
    public required string RawType; // string/hash/list/set/zset/stream
    public long? ExpireAt;          // null = 永久
    public byte[]? Str;
    public List<byte[]> List = new();
    public List<KeyValuePair<byte[], byte[]>> Hash = new();
    public List<byte[]> Set = new();
    public List<KeyValuePair<byte[], double>> ZSet = new();

    public long? Length => RawType switch
    {
        "string" => Str?.LongLength ?? 0,
        "hash" => Hash.Count,
        "list" => List.Count,
        "set" => Set.Count,
        "zset" => ZSet.Count,
        _ => null
    };

    public FakeRedisEntry Clone()
    {
        var c = (FakeRedisEntry)MemberwiseClone();
        c.Str = Str?.ToArray();
        c.List = new List<byte[]>(List);
        c.Hash = new List<KeyValuePair<byte[], byte[]>>(Hash);
        c.Set = new List<byte[]>(Set);
        c.ZSet = new List<KeyValuePair<byte[], double>>(ZSet);
        return c;
    }
}

internal sealed class FakeRedisServer
{
    public int DatabaseCount = 16;
    public bool ConfigAllowed = true;
    public bool FailPing;
    public string? ExpectedPassword;
    public string? ExpectedUser;
    public long NowSeconds = 1_000_000;
    public readonly Dictionary<int, Dictionary<string, FakeRedisEntry>> Dbs = new();
    public readonly List<string> ExecutedCommands = new();
    public readonly Dictionary<string, TimeSpan> CommandDelays = new();

    public Dictionary<string, FakeRedisEntry> Db(int db)
    {
        if (!Dbs.TryGetValue(db, out var map)) Dbs[db] = map = new Dictionary<string, FakeRedisEntry>();
        return map;
    }

    public static string KeyId(byte[] key) => Convert.ToBase64String(key);

    public FakeRedisEntry? GetEntry(int db, byte[] key)
    {
        var map = Db(db);
        if (!map.TryGetValue(KeyId(key), out var e)) return null;
        if (e.ExpireAt is { } exp && exp <= NowSeconds) { map.Remove(KeyId(key)); return null; }
        return e;
    }

    public void PutEntry(int db, byte[] key, FakeRedisEntry e) => Db(db)[KeyId(key)] = e;

    public void SeedString(int db, string key, string value, int? ttlSeconds = null)
    {
        var e = new FakeRedisEntry { RawType = "string", Str = Encoding.UTF8.GetBytes(value), ExpireAt = ttlSeconds is { } t ? NowSeconds + t : null };
        PutEntry(db, Encoding.UTF8.GetBytes(key), e);
    }

    public void SeedHash(int db, string key, int fieldCount, int? ttlSeconds = null)
    {
        var e = new FakeRedisEntry { RawType = "hash", ExpireAt = ttlSeconds is { } t ? NowSeconds + t : null };
        for (int i = 0; i < fieldCount; i++)
            e.Hash.Add(new(Encoding.UTF8.GetBytes($"f{i}"), Encoding.UTF8.GetBytes($"v{i}")));
        PutEntry(db, Encoding.UTF8.GetBytes(key), e);
    }

    public void SeedList(int db, string key, params string[] values)
    {
        var e = new FakeRedisEntry { RawType = "list" };
        foreach (var v in values) e.List.Add(Encoding.UTF8.GetBytes(v));
        PutEntry(db, Encoding.UTF8.GetBytes(key), e);
    }

    public void SeedSet(int db, string key, params string[] members)
    {
        var e = new FakeRedisEntry { RawType = "set" };
        foreach (var m in members) if (!e.Set.Any(x => x.SequenceEqual(Encoding.UTF8.GetBytes(m)))) e.Set.Add(Encoding.UTF8.GetBytes(m));
        PutEntry(db, Encoding.UTF8.GetBytes(key), e);
    }

    public void SeedZSet(int db, string key, params (string Member, double Score)[] members)
    {
        var e = new FakeRedisEntry { RawType = "zset" };
        foreach (var (m, s) in members) UpsertZ(e, Encoding.UTF8.GetBytes(m), s);
        SortZ(e);
        PutEntry(db, Encoding.UTF8.GetBytes(key), e);
    }

    public static void UpsertZ(FakeRedisEntry e, byte[] member, double score)
    {
        int idx = e.ZSet.FindIndex(kv => kv.Key.SequenceEqual(member));
        if (idx >= 0) e.ZSet[idx] = new(member, score);
        else e.ZSet.Add(new(member, score));
    }

    public static void SortZ(FakeRedisEntry e) => e.ZSet.Sort((a, b) => a.Value != b.Value ? a.Value.CompareTo(b.Value) : CompareBytes(a.Key, b.Key));

    public static int CompareBytes(byte[] a, byte[] b)
    {
        int n = Math.Min(a.Length, b.Length);
        for (int i = 0; i < n; i++) if (a[i] != b[i]) return a[i].CompareTo(b[i]);
        return a.Length.CompareTo(b.Length);
    }

    public static bool GlobMatch(string value, string pattern)
    {
        var regex = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
        return Regex.IsMatch(value, regex, RegexOptions.Singleline);
    }
}

internal sealed class FakeRedisSession(FakeRedisServer server, ConnectionProfile profile) : IRedisSession
{
    public bool Disposed { get; private set; }
    public ConnectionProfile Profile => profile;
    public static int TotalDisposed;
    public bool IsClosed => server.GetEntry(0, Array.Empty<byte>()) is null && false;

    private void EnsureNotDisposed() { if (Disposed) throw new ObjectDisposedException(nameof(FakeRedisSession)); }

    public Task TestAsync(CancellationToken ct)
    {
        EnsureNotDisposed(); ct.ThrowIfCancellationRequested();
        if (server.FailPing) throw new InvalidOperationException("WRONGPASS invalid username-password pair");
        return Task.CompletedTask;
    }

    public Task<int> GetDatabaseCountAsync(CancellationToken ct)
    {
        EnsureNotDisposed(); ct.ThrowIfCancellationRequested();
        return Task.FromResult(server.ConfigAllowed ? server.DatabaseCount : 16);
    }

    private static RedisKeyKind MapKind(string raw) => raw switch
    {
        "string" => RedisKeyKind.String, "hash" => RedisKeyKind.Hash, "list" => RedisKeyKind.List,
        "set" => RedisKeyKind.Set, "zset" => RedisKeyKind.SortedSet, "stream" => RedisKeyKind.Stream, _ => RedisKeyKind.Other
    };

    public Task<RedisKeyScanPage> ScanKeysAsync(int db, string pattern, string cursor, int count, RedisKeyKind? kindFilter, CancellationToken ct)
    {
        EnsureNotDisposed(); ct.ThrowIfCancellationRequested();
        var map = server.Db(db);
        foreach (var k in map.Keys.ToList()) server.GetEntry(db, Convert.FromBase64String(k));
        var allKeys = map.Values
            .Where(e => kindFilter is null || MapKind(e.RawType) == kindFilter)
            .Select(e => FindKeyBytes(map, e))
            .Where(k => FakeRedisServer.GlobMatch(Encoding.UTF8.GetString(k), string.IsNullOrEmpty(pattern) ? "*" : pattern))
            .OrderBy(k => FakeRedisServer.KeyId(k), StringComparer.Ordinal)
            .ToList();
        int start = cursor == "0" || string.IsNullOrEmpty(cursor) ? 0 : int.TryParse(cursor, out var c) ? Math.Max(0, c) : 0;
        if (start >= allKeys.Count) return Task.FromResult(new RedisKeyScanPage(Array.Empty<RedisKeyEntry>(), "0", false, allKeys.Count));
        var page = allKeys.Skip(start).Take(count).ToList();
        string next = start + page.Count >= allKeys.Count ? "0" : (start + page.Count).ToString();
        var entries = page.Select(k =>
        {
            var e = server.GetEntry(db, k)!;
            return new RedisKeyEntry(k, RedisValueCodec.DecodeText(k).Text, MapKind(e.RawType), e.RawType);
        }).ToArray();
        return Task.FromResult(new RedisKeyScanPage(entries, next, next != "0", allKeys.Count));
    }

    private static byte[] FindKeyBytes(Dictionary<string, FakeRedisEntry> map, FakeRedisEntry entry)
        => Convert.FromBase64String(map.First(kv => ReferenceEquals(kv.Value, entry)).Key);

    public Task<RedisKeyMeta?> GetKeyMetaAsync(int db, byte[] key, CancellationToken ct)
    {
        EnsureNotDisposed(); ct.ThrowIfCancellationRequested();
        return Task.FromResult(MetaOf(db, key));
    }

    private RedisKeyMeta? MetaOf(int db, byte[] key)
    {
        var e = server.GetEntry(db, key);
        if (e is null) return null;
        long ttl = e.ExpireAt is { } exp ? Math.Max(0, exp - server.NowSeconds) : -1;
        return new RedisKeyMeta(MapKind(e.RawType), e.RawType, e.Length, ttl);
    }

    public Task<byte[]?> GetStringAsync(int db, byte[] key, CancellationToken ct)
    {
        EnsureNotDisposed(); ct.ThrowIfCancellationRequested();
        var e = server.GetEntry(db, key);
        if (e is null) return Task.FromResult<byte[]?>(null);
        if (e.RawType != "string") throw new InvalidOperationException("WRONGTYPE Operation against a key holding the wrong kind of value");
        return Task.FromResult(e.Str?.ToArray());
    }

    public Task<RedisWriteResult> SetStringAsync(int db, byte[] key, byte[] value, RedisExpiryMode expiryMode, int seconds, bool onlyIfExists, CancellationToken ct)
    {
        EnsureNotDisposed(); ct.ThrowIfCancellationRequested();
        if (expiryMode == RedisExpiryMode.ExpireAfter && seconds < 1) throw new ArgumentException("请输入大于等于 1 的整数秒数。");
        var existing = server.GetEntry(db, key);
        if (onlyIfExists && existing is null) return Task.FromResult(new RedisWriteResult(RedisKeyWriteStatus.KeyMissing, null, "该 Key 已不存在"));
        var entry = new FakeRedisEntry { RawType = "string", Str = value.ToArray() };
        if (expiryMode == RedisExpiryMode.KeepExisting && existing?.ExpireAt is { } exp) entry.ExpireAt = exp;
        else if (expiryMode == RedisExpiryMode.ExpireAfter) entry.ExpireAt = server.NowSeconds + seconds;
        server.PutEntry(db, key, entry);
        return Task.FromResult(RedisWriteResult.Ok(MetaOf(db, key)));
    }

    public Task<RedisHashPage> ScanHashAsync(int db, byte[] key, string cursor, int count, string fieldPattern, CancellationToken ct)
    {
        EnsureNotDisposed(); ct.ThrowIfCancellationRequested();
        var e = server.GetEntry(db, key);
        if (e is null) return Task.FromResult(new RedisHashPage(Array.Empty<KeyValuePair<byte[], byte[]>>(), "0", false, 0));
        if (e.RawType != "hash") throw new InvalidOperationException("WRONGTYPE Operation against a key holding the wrong kind of value");
        var matched = e.Hash.Where(kv => FakeRedisServer.GlobMatch(Encoding.UTF8.GetString(kv.Key), string.IsNullOrEmpty(fieldPattern) ? "*" : fieldPattern)).ToList();
        int start = cursor == "0" || string.IsNullOrEmpty(cursor) ? 0 : int.TryParse(cursor, out var c) ? Math.Max(0, c) : 0;
        var page = start >= matched.Count ? new List<KeyValuePair<byte[], byte[]>>() : matched.Skip(start).Take(count).ToList();
        string next = start + page.Count >= matched.Count ? "0" : (start + page.Count).ToString();
        return Task.FromResult(new RedisHashPage(page, next, next != "0", e.Hash.Count));
    }

    private static RedisWriteResult CheckContainer(FakeRedisServer server, int db, byte[] key, string expected, Func<RedisKeyMeta?> metaFn, out FakeRedisEntry? entry)
    {
        entry = server.GetEntry(db, key);
        if (entry is null) return new RedisWriteResult(RedisKeyWriteStatus.KeyMissing, null, "该 Key 已不存在");
        if (entry.RawType != expected) return new RedisWriteResult(RedisKeyWriteStatus.WrongType, metaFn(), "键类型已变更");
        return RedisWriteResult.Ok();
    }

    public Task<RedisWriteResult> PutHashFieldAsync(int db, byte[] key, byte[] field, byte[] value, bool isNew, CancellationToken ct)
    {
        EnsureNotDisposed(); ct.ThrowIfCancellationRequested();
        var e = server.GetEntry(db, key);
        if (e is null)
        {
            if (!isNew) return Task.FromResult(new RedisWriteResult(RedisKeyWriteStatus.KeyMissing, null, "该 Key 已不存在"));
            e = new FakeRedisEntry { RawType = "hash" };
            server.PutEntry(db, key, e);
        }
        if (e.RawType != "hash") return Task.FromResult(new RedisWriteResult(RedisKeyWriteStatus.WrongType, MetaOf(db, key), "键类型已变更"));
        int idx = e.Hash.FindIndex(kv => kv.Key.SequenceEqual(field));
        if (isNew && idx >= 0) return Task.FromResult(new RedisWriteResult(RedisKeyWriteStatus.KeyAlreadyExists, MetaOf(db, key), "字段已存在"));
        if (idx >= 0) e.Hash[idx] = new(field, value.ToArray());
        else e.Hash.Add(new(field, value.ToArray()));
        return Task.FromResult(RedisWriteResult.Ok(MetaOf(db, key)));
    }

    public Task<RedisWriteResult> DeleteHashFieldAsync(int db, byte[] key, byte[] field, CancellationToken ct)
    {
        EnsureNotDisposed(); ct.ThrowIfCancellationRequested();
        var check = CheckContainer(server, db, key, "hash", () => MetaOf(db, key), out var e);
        if (e is null) return Task.FromResult(check);
        e!.Hash.RemoveAll(kv => kv.Key.SequenceEqual(field));
        if (e.Hash.Count == 0) server.Db(db).Remove(FakeRedisServer.KeyId(key)); // Redis 空 Hash 会被删除
        return Task.FromResult(RedisWriteResult.Ok(MetaOf(db, key)));
    }

    public Task<RedisListPage> GetListPageAsync(int db, byte[] key, long offset, int count, CancellationToken ct)
    {
        EnsureNotDisposed(); ct.ThrowIfCancellationRequested();
        var e = server.GetEntry(db, key);
        if (e is null) return Task.FromResult(new RedisListPage(Array.Empty<byte[]>(), offset, 0, false));
        if (e.RawType != "list") throw new InvalidOperationException("WRONGTYPE Operation against a key holding the wrong kind of value");
        var page = e.List.Skip((int)Math.Min(int.MaxValue, offset)).Take(count).ToList();
        return Task.FromResult(new RedisListPage(page, offset, e.List.Count, offset + page.Count < e.List.Count));
    }

    public Task<RedisWriteResult> SetListAtAsync(int db, byte[] key, long index, byte[] value, CancellationToken ct)
    {
        EnsureNotDisposed(); ct.ThrowIfCancellationRequested();
        var check = CheckContainer(server, db, key, "list", () => MetaOf(db, key), out var e);
        if (e is null) return Task.FromResult(check);
        if (index < 0 || index >= e!.List.Count) return Task.FromResult(new RedisWriteResult(RedisKeyWriteStatus.InvalidArgument, MetaOf(db, key), "参数或下标超出有效范围"));
        e.List[(int)index] = value.ToArray();
        return Task.FromResult(RedisWriteResult.Ok(MetaOf(db, key)));
    }

    public Task<RedisWriteResult> InsertListAtAsync(int db, byte[] key, long index, byte[] value, bool append, CancellationToken ct)
    {
        EnsureNotDisposed(); ct.ThrowIfCancellationRequested();
        var check = CheckContainer(server, db, key, "list", () => MetaOf(db, key), out var e);
        if (e is null) return Task.FromResult(check);
        if (append || index == e!.List.Count) { e.List.Add(value.ToArray()); return Task.FromResult(RedisWriteResult.Ok(MetaOf(db, key))); }
        if (index < 0 || index > e.List.Count) return Task.FromResult(new RedisWriteResult(RedisKeyWriteStatus.InvalidArgument, MetaOf(db, key), "参数或下标超出有效范围"));
        e.List.Insert((int)index, value.ToArray());
        return Task.FromResult(RedisWriteResult.Ok(MetaOf(db, key)));
    }

    public Task<RedisWriteResult> RemoveListAtAsync(int db, byte[] key, long index, CancellationToken ct)
    {
        EnsureNotDisposed(); ct.ThrowIfCancellationRequested();
        var check = CheckContainer(server, db, key, "list", () => MetaOf(db, key), out var e);
        if (e is null) return Task.FromResult(check);
        if (index < 0 || index >= e!.List.Count) return Task.FromResult(new RedisWriteResult(RedisKeyWriteStatus.InvalidArgument, MetaOf(db, key), "参数或下标超出有效范围"));
        e.List.RemoveAt((int)index);
        if (e.List.Count == 0) server.Db(db).Remove(FakeRedisServer.KeyId(key));
        return Task.FromResult(RedisWriteResult.Ok(MetaOf(db, key)));
    }

    public Task<RedisSetPage> ScanSetAsync(int db, byte[] key, string cursor, int count, CancellationToken ct)
    {
        EnsureNotDisposed(); ct.ThrowIfCancellationRequested();
        var e = server.GetEntry(db, key);
        if (e is null) return Task.FromResult(new RedisSetPage(Array.Empty<byte[]>(), "0", false));
        if (e.RawType != "set") throw new InvalidOperationException("WRONGTYPE Operation against a key holding the wrong kind of value");
        int start = cursor == "0" || string.IsNullOrEmpty(cursor) ? 0 : int.TryParse(cursor, out var c) ? Math.Max(0, c) : 0;
        var page = start >= e.Set.Count ? new List<byte[]>() : e.Set.Skip(start).Take(count).ToList();
        string next = start + page.Count >= e.Set.Count ? "0" : (start + page.Count).ToString();
        return Task.FromResult(new RedisSetPage(page, next, next != "0"));
    }

    public Task<RedisWriteResult> AddSetMemberAsync(int db, byte[] key, byte[] member, bool onlyNew, CancellationToken ct)
    {
        EnsureNotDisposed(); ct.ThrowIfCancellationRequested();
        var check = CheckContainer(server, db, key, "set", () => MetaOf(db, key), out var e);
        if (e is null)
        {
            if (!onlyNew) return Task.FromResult(check);
            e = new FakeRedisEntry { RawType = "set" }; server.PutEntry(db, key, e);
        }
        bool exists = e!.Set.Any(x => x.SequenceEqual(member));
        if (onlyNew && exists) return Task.FromResult(new RedisWriteResult(RedisKeyWriteStatus.KeyAlreadyExists, MetaOf(db, key), "成员已存在"));
        if (!exists) e.Set.Add(member.ToArray());
        return Task.FromResult(RedisWriteResult.Ok(MetaOf(db, key)));
    }

    public Task<RedisWriteResult> RemoveSetMemberAsync(int db, byte[] key, byte[] member, CancellationToken ct)
    {
        EnsureNotDisposed(); ct.ThrowIfCancellationRequested();
        var check = CheckContainer(server, db, key, "set", () => MetaOf(db, key), out var e);
        if (e is null) return Task.FromResult(check);
        e!.Set.RemoveAll(x => x.SequenceEqual(member));
        if (e.Set.Count == 0) server.Db(db).Remove(FakeRedisServer.KeyId(key));
        return Task.FromResult(RedisWriteResult.Ok(MetaOf(db, key)));
    }

    public Task<RedisZSetPage> GetZSetPageAsync(int db, byte[] key, long offset, int count, CancellationToken ct)
    {
        EnsureNotDisposed(); ct.ThrowIfCancellationRequested();
        var e = server.GetEntry(db, key);
        if (e is null) return Task.FromResult(new RedisZSetPage(Array.Empty<KeyValuePair<byte[], double>>(), offset, 0, false));
        if (e.RawType != "zset") throw new InvalidOperationException("WRONGTYPE Operation against a key holding the wrong kind of value");
        FakeRedisServer.SortZ(e);
        var page = e.ZSet.Skip((int)Math.Min(int.MaxValue, offset)).Take(count).ToList();
        return Task.FromResult(new RedisZSetPage(page, offset, e.ZSet.Count, offset + page.Count < e.ZSet.Count));
    }

    public Task<RedisWriteResult> UpsertZSetMemberAsync(int db, byte[] key, byte[] member, double score, bool onlyNew, CancellationToken ct)
    {
        EnsureNotDisposed(); ct.ThrowIfCancellationRequested();
        if (double.IsNaN(score) || double.IsInfinity(score)) throw new ArgumentException("分数必须是有限数值。");
        var check = CheckContainer(server, db, key, "zset", () => MetaOf(db, key), out var e);
        if (e is null)
        {
            if (!onlyNew) return Task.FromResult(check);
            e = new FakeRedisEntry { RawType = "zset" }; server.PutEntry(db, key, e);
        }
        bool exists = e!.ZSet.Any(kv => kv.Key.SequenceEqual(member));
        if (onlyNew && exists) return Task.FromResult(new RedisWriteResult(RedisKeyWriteStatus.KeyAlreadyExists, MetaOf(db, key), "成员已存在"));
        FakeRedisServer.UpsertZ(e, member, score);
        FakeRedisServer.SortZ(e);
        return Task.FromResult(RedisWriteResult.Ok(MetaOf(db, key)));
    }

    public Task<RedisWriteResult> RemoveZSetMemberAsync(int db, byte[] key, byte[] member, CancellationToken ct)
    {
        EnsureNotDisposed(); ct.ThrowIfCancellationRequested();
        var check = CheckContainer(server, db, key, "zset", () => MetaOf(db, key), out var e);
        if (e is null) return Task.FromResult(check);
        e!.ZSet.RemoveAll(kv => kv.Key.SequenceEqual(member));
        if (e.ZSet.Count == 0) server.Db(db).Remove(FakeRedisServer.KeyId(key));
        return Task.FromResult(RedisWriteResult.Ok(MetaOf(db, key)));
    }

    public Task<bool> CreateKeyAtomicAsync(int db, RedisKeyKind kind, byte[] key, byte[]? stringValue, IReadOnlyList<KeyValuePair<byte[], byte[]>>? hashFields, IReadOnlyList<byte[]>? listItems, IReadOnlyList<byte[]>? setMembers, IReadOnlyList<KeyValuePair<byte[], double>>? zItems, int? ttlSeconds, CancellationToken ct)
    {
        EnsureNotDisposed(); ct.ThrowIfCancellationRequested();
        if (ttlSeconds is < 1) throw new ArgumentException("请输入大于等于 1 的整数秒数。");
        if (server.GetEntry(db, key) is not null) return Task.FromResult(false);
        var e = new FakeRedisEntry { RawType = kind switch { RedisKeyKind.String => "string", RedisKeyKind.Hash => "hash", RedisKeyKind.List => "list", RedisKeyKind.Set => "set", RedisKeyKind.SortedSet => "zset", _ => "other" }, ExpireAt = ttlSeconds is { } t ? server.NowSeconds + t : null };
        switch (kind)
        {
            case RedisKeyKind.String: e.Str = stringValue?.ToArray() ?? Array.Empty<byte>(); break;
            case RedisKeyKind.Hash:
                if (hashFields is null || hashFields.Count == 0) throw new ArgumentException("Hash 初始字段不能为空。");
                e.Hash.AddRange(hashFields); break;
            case RedisKeyKind.List:
                if (listItems is null || listItems.Count == 0) throw new ArgumentException("List 初始元素不能为空。");
                e.List.AddRange(listItems); break;
            case RedisKeyKind.Set:
                if (setMembers is null || setMembers.Count == 0) throw new ArgumentException("Set 初始成员不能为空。");
                foreach (var m in setMembers) if (!e.Set.Any(x => x.SequenceEqual(m))) e.Set.Add(m); break;
            case RedisKeyKind.SortedSet:
                if (zItems is null || zItems.Count == 0) throw new ArgumentException("Sorted Set 初始成员不能为空。");
                foreach (var kv in zItems) FakeRedisServer.UpsertZ(e, kv.Key, kv.Value); FakeRedisServer.SortZ(e); break;
        }
        server.PutEntry(db, key, e);
        return Task.FromResult(true);
    }

    public Task<RedisWriteResult> RenameKeyAsync(int db, byte[] oldKey, byte[] newKey, bool overwrite, CancellationToken ct)
    {
        EnsureNotDisposed(); ct.ThrowIfCancellationRequested();
        if (oldKey.SequenceEqual(newKey)) throw new ArgumentException("新名称与原名称相同。");
        var e = server.GetEntry(db, oldKey);
        if (e is null) return Task.FromResult(new RedisWriteResult(RedisKeyWriteStatus.KeyMissing, null, "该 Key 已不存在"));
        var target = server.GetEntry(db, newKey);
        if (target is not null && !overwrite) return Task.FromResult(new RedisWriteResult(RedisKeyWriteStatus.KeyAlreadyExists, MetaOf(db, newKey), "目标 Key 名称已存在"));
        server.Db(db).Remove(FakeRedisServer.KeyId(oldKey));
        server.PutEntry(db, newKey, e);
        return Task.FromResult(RedisWriteResult.Ok(MetaOf(db, newKey)));
    }

    public Task<RedisWriteResult> DeleteKeyAsync(int db, byte[] key, CancellationToken ct)
    {
        EnsureNotDisposed(); ct.ThrowIfCancellationRequested();
        var e = server.GetEntry(db, key);
        if (e is null) return Task.FromResult(new RedisWriteResult(RedisKeyWriteStatus.KeyMissing, null, "该 Key 已不存在"));
        server.Db(db).Remove(FakeRedisServer.KeyId(key));
        return Task.FromResult(new RedisWriteResult(RedisKeyWriteStatus.Success, null));
    }

    public Task<bool> SetExpiryAsync(int db, byte[] key, RedisExpiryMode mode, int seconds, CancellationToken ct)
    {
        EnsureNotDisposed(); ct.ThrowIfCancellationRequested();
        if (mode == RedisExpiryMode.ExpireAfter && seconds < 1) throw new ArgumentException("请输入大于等于 1 的整数秒数。");
        var e = server.GetEntry(db, key);
        if (e is null) return Task.FromResult(false);
        if (mode == RedisExpiryMode.Persist) e.ExpireAt = null;
        else if (mode == RedisExpiryMode.ExpireAfter) e.ExpireAt = server.NowSeconds + seconds;
        return Task.FromResult(true);
    }

    public ValueTask DisposeAsync()
    {
        if (!Disposed) { Disposed = true; TotalDisposed++; }
        return ValueTask.CompletedTask;
    }
}

internal sealed class FakeRedisConsoleSession(FakeRedisServer server, ConnectionProfile profile) : IRedisConsoleSession
{
    public int CurrentDatabase { get; private set; } = int.TryParse(profile.Database, out int d) && d >= 0 ? d : 0;
    public bool Disposed { get; private set; }
    public bool Authenticated;
    public int ReconnectCount;
    public readonly List<string> SeenCommands = new();
    public Guid ProfileId => profile.Id;

    public async Task<RedisCommandReply> ExecuteAsync(IReadOnlyList<byte[]> args, CancellationToken ct)
    {
        if (Disposed) throw new ObjectDisposedException(nameof(FakeRedisConsoleSession));
        if (args.Count == 0) throw new ArgumentException("命令不能为空。");
        string cmd = Encoding.ASCII.GetString(args[0]).ToUpperInvariant();

        if (server.CommandDelays.TryGetValue(cmd, out var delay))
        {
            try { await Task.Delay(delay, ct); }
            catch (OperationCanceledException) { throw; }
        }
        ct.ThrowIfCancellationRequested();

        string masked = RedisCommandParser.MaskSecrets(args);
        SeenCommands.Add(masked);
        server.ExecutedCommands.Add(cmd);

        if (server.ExpectedPassword is not null && !Authenticated && cmd is not ("AUTH" or "PING"))
            return RedisCommandReply.Err("NOAUTH Authentication required.");

        switch (cmd)
        {
            case "PING": return RedisCommandReply.Simple(args.Count > 1 ? Encoding.UTF8.GetString(args[1]) : "PONG");
            case "SLOWCMD": return RedisCommandReply.Simple("SLOW_DONE");
            case "AUTH":
                bool okUser = server.ExpectedUser is null || (args.Count >= 3 && Encoding.UTF8.GetString(args[args.Count - 2]) == server.ExpectedUser);
                string? pass = args.Count > 0 ? Encoding.UTF8.GetString(args[^1]) : "";
                if ((server.ExpectedPassword ?? "") != pass || !okUser) return RedisCommandReply.Err("WRONGPASS invalid username-password pair or user is disabled.");
                Authenticated = true; return RedisCommandReply.Simple("OK");
            case "SELECT":
                if (args.Count < 2 || !int.TryParse(Encoding.ASCII.GetString(args[1]), out int db)) return RedisCommandReply.Err("ERR invalid DB index");
                if (db < 0 || db >= server.DatabaseCount) return RedisCommandReply.Err("ERR DB index is out of range");
                CurrentDatabase = db; return RedisCommandReply.Simple("OK");
            case "GET":
            {
                var v = server.GetEntry(CurrentDatabase, args[1]);
                if (v is null || v.RawType != "string") return v is null ? RedisCommandReply.Null() : RedisCommandReply.Err("WRONGTYPE Operation against a key holding the wrong kind of value");
                return RedisCommandReply.Simple(RedisValueCodec.DecodeText(v.Str ?? Array.Empty<byte>()).Text);
            }
            case "SET":
                if (args.Count < 3) return RedisCommandReply.Err("ERR wrong number of arguments for 'set' command");
                server.PutEntry(CurrentDatabase, args[1], new FakeRedisEntry { RawType = "string", Str = args[2].ToArray() });
                return RedisCommandReply.Simple("OK");
            case "HGETALL":
            {
                var h = server.GetEntry(CurrentDatabase, args[1]);
                if (h is null) return RedisCommandReply.Arr(Array.Empty<RedisCommandReply>());
                var items = new List<RedisCommandReply>();
                foreach (var kv in h.Hash) { items.Add(RedisCommandReply.Simple(Encoding.UTF8.GetString(kv.Key))); items.Add(RedisCommandReply.Simple(RedisValueCodec.DecodeText(kv.Value).Text)); }
                return RedisCommandReply.Arr(items);
            }
            case "LRANGE":
            {
                var l = server.GetEntry(CurrentDatabase, args[1]);
                if (l is null) return RedisCommandReply.Arr(Array.Empty<RedisCommandReply>());
                int start = int.Parse(Encoding.ASCII.GetString(args[2])), stop = int.Parse(Encoding.ASCII.GetString(args[3]));
                var list = l.List.Skip(Math.Max(0, start)).Take(Math.Max(0, stop - start + 1)).Select(b => RedisCommandReply.Simple(RedisValueCodec.DecodeText(b).Text)).ToArray();
                return RedisCommandReply.Arr(list);
            }
            case "TYPE":
            {
                var e = server.GetEntry(CurrentDatabase, args[1]);
                return RedisCommandReply.Simple(e?.RawType ?? "none");
            }
            case "TTL":
            {
                var m = new FakeRedisSession(server, profile);
                var meta = await m.GetKeyMetaAsync(CurrentDatabase, args[1], ct);
                return meta is null ? RedisCommandReply.Num(-2) : RedisCommandReply.Num(meta.TtlSeconds);
            }
            case "DEL":
            {
                int removed = 0;
                foreach (var k in args.Skip(1)) if (server.Db(CurrentDatabase).Remove(FakeRedisServer.KeyId(k))) removed++;
                return RedisCommandReply.Num(removed);
            }
            case "FLUSHDB": server.Db(CurrentDatabase).Clear(); return RedisCommandReply.Simple("OK");
            case "FLUSHALL": server.Dbs.Clear(); return RedisCommandReply.Simple("OK");
            case "DBSIZE": return RedisCommandReply.Num(server.Db(CurrentDatabase).Count);
            case "SHUTDOWN": return RedisCommandReply.Err("ERR shutdown simulated in fake session");
            default: return RedisCommandReply.Err($"ERR unknown command '{cmd.ToLowerInvariant()}'");
        }
    }

    public Task ReconnectToCurrentDatabaseAsync(CancellationToken ct)
    {
        ReconnectCount++;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
}

internal sealed class FakeRedisSessionFactory : IRedisSessionFactory
{
    public readonly FakeRedisServer Server = new();
    private readonly Dictionary<Guid, FakeRedisSession> _shared = new();
    public readonly List<FakeRedisConsoleSession> Consoles = new();
    public readonly List<Guid> ReleasedIds = new();
    public bool CloseAllCalled;

    public IRedisSession GetSharedSession(ConnectionProfile profile)
    {
        lock (_shared)
        {
            if (!_shared.TryGetValue(profile.Id, out var s) || s.Disposed)
                _shared[profile.Id] = s = new FakeRedisSession(Server, profile);
            return s;
        }
    }

    public IRedisConsoleSession CreateConsoleSession(ConnectionProfile profile)
    {
        var c = new FakeRedisConsoleSession(Server, profile);
        Consoles.Add(c);
        return c;
    }

    public async Task ReleaseConnectionAsync(Guid profileId)
    {
        ReleasedIds.Add(profileId);
        var toDispose = new List<IAsyncDisposable>();
        lock (_shared)
        {
            if (_shared.Remove(profileId, out var s)) toDispose.Add(s);
        }
        toDispose.AddRange(Consoles.Where(c => !c.Disposed && c.ProfileId == profileId).ToList());
        foreach (var item in toDispose) await item.DisposeAsync();
    }

    public Task CloseAllAsync()
    {
        CloseAllCalled = true;
        foreach (var s in _shared.Values) _ = s.DisposeAsync();
        foreach (var c in Consoles) _ = c.DisposeAsync();
        _shared.Clear();
        return Task.CompletedTask;
    }

    public int SharedSessionCount => _shared.Count(s => !s.Value.Disposed);
}

