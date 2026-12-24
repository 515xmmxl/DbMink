using DbMink.Models;

namespace DbMink.Providers;

public enum RedisKeyKind { String, Hash, List, Set, SortedSet, Stream, Other }
public enum RedisExpiryMode { KeepExisting, ExpireAfter, Persist }
public enum RedisKeyWriteStatus { Success, KeyMissing, WrongType, KeyAlreadyExists, InvalidArgument }
public enum RedisReplyKind { Text, Integer, Nil, Array, Error }

public sealed record RedisKeyEntry(byte[] KeyBytes, string DisplayKey, RedisKeyKind Kind, string RawTypeName);
public sealed record RedisKeyScanPage(IReadOnlyList<RedisKeyEntry> Items, string NextCursor, bool HasMore, long TotalLoadedHint);
public sealed record RedisKeyMeta(RedisKeyKind Kind, string RawTypeName, long? Length, long TtlSeconds);
public sealed record RedisWriteResult(RedisKeyWriteStatus Status, RedisKeyMeta? CurrentMeta = null, string? Message = null)
{
    public static RedisWriteResult Ok(RedisKeyMeta? meta = null) => new(RedisKeyWriteStatus.Success, meta);
}
public sealed record RedisHashPage(IReadOnlyList<KeyValuePair<byte[], byte[]>> Entries, string NextCursor, bool HasMore, long? TotalLength);
public sealed record RedisListPage(IReadOnlyList<byte[]> Items, long Offset, long TotalLength, bool HasNextPage);
public sealed record RedisSetPage(IReadOnlyList<byte[]> Members, string NextCursor, bool HasMore);
public sealed record RedisZSetPage(IReadOnlyList<KeyValuePair<byte[], double>> Entries, long Offset, long TotalLength, bool HasNextPage);
public sealed record RedisCommandReply(RedisReplyKind Kind, string? Text = null, long Integer = 0, IReadOnlyList<RedisCommandReply>? Items = null)
{
    public static RedisCommandReply Simple(string text) => new(RedisReplyKind.Text, Text: text);
    public static RedisCommandReply Err(string text) => new(RedisReplyKind.Error, Text: text);
    public static RedisCommandReply Num(long value) => new(RedisReplyKind.Integer, Integer: value);
    public static RedisCommandReply Null() => new(RedisReplyKind.Nil);
    public static RedisCommandReply Arr(IReadOnlyList<RedisCommandReply> items) => new(RedisReplyKind.Array, Items: items);
}

public interface IRedisSession : IAsyncDisposable
{
    Task TestAsync(CancellationToken ct);
    Task<int> GetDatabaseCountAsync(CancellationToken ct);
    Task<RedisKeyScanPage> ScanKeysAsync(int db, string pattern, string cursor, int count, RedisKeyKind? kindFilter, CancellationToken ct);
    Task<RedisKeyMeta?> GetKeyMetaAsync(int db, byte[] key, CancellationToken ct);
    Task<byte[]?> GetStringAsync(int db, byte[] key, CancellationToken ct);
    Task<RedisWriteResult> SetStringAsync(int db, byte[] key, byte[] value, RedisExpiryMode expiryMode, int seconds, bool onlyIfExists, CancellationToken ct);
    Task<RedisHashPage> ScanHashAsync(int db, byte[] key, string cursor, int count, string fieldPattern, CancellationToken ct);
    Task<RedisWriteResult> PutHashFieldAsync(int db, byte[] key, byte[] field, byte[] value, bool isNew, CancellationToken ct);
    Task<RedisWriteResult> DeleteHashFieldAsync(int db, byte[] key, byte[] field, CancellationToken ct);
    Task<RedisListPage> GetListPageAsync(int db, byte[] key, long offset, int count, CancellationToken ct);
    Task<RedisWriteResult> SetListAtAsync(int db, byte[] key, long index, byte[] value, CancellationToken ct);
    Task<RedisWriteResult> InsertListAtAsync(int db, byte[] key, long index, byte[] value, bool append, CancellationToken ct);
    Task<RedisWriteResult> RemoveListAtAsync(int db, byte[] key, long index, CancellationToken ct);
    Task<RedisSetPage> ScanSetAsync(int db, byte[] key, string cursor, int count, CancellationToken ct);
    Task<RedisWriteResult> AddSetMemberAsync(int db, byte[] key, byte[] member, bool onlyNew, CancellationToken ct);
    Task<RedisWriteResult> RemoveSetMemberAsync(int db, byte[] key, byte[] member, CancellationToken ct);
    Task<RedisZSetPage> GetZSetPageAsync(int db, byte[] key, long offset, int count, CancellationToken ct);
    Task<RedisWriteResult> UpsertZSetMemberAsync(int db, byte[] key, byte[] member, double score, bool onlyNew, CancellationToken ct);
    Task<RedisWriteResult> RemoveZSetMemberAsync(int db, byte[] key, byte[] member, CancellationToken ct);
    Task<bool> CreateKeyAtomicAsync(int db, RedisKeyKind kind, byte[] key, byte[]? stringValue, IReadOnlyList<KeyValuePair<byte[], byte[]>>? hashFields, IReadOnlyList<byte[]>? listItems, IReadOnlyList<byte[]>? setMembers, IReadOnlyList<KeyValuePair<byte[], double>>? zItems, int? ttlSeconds, CancellationToken ct);
    Task<RedisWriteResult> RenameKeyAsync(int db, byte[] oldKey, byte[] newKey, bool overwrite, CancellationToken ct);
    Task<RedisWriteResult> DeleteKeyAsync(int db, byte[] key, CancellationToken ct);
    Task<bool> SetExpiryAsync(int db, byte[] key, RedisExpiryMode mode, int seconds, CancellationToken ct);
}

public interface IRedisConsoleSession : IAsyncDisposable
{
    int CurrentDatabase { get; }
    Task<RedisCommandReply> ExecuteAsync(IReadOnlyList<byte[]> args, CancellationToken ct);
    Task ReconnectToCurrentDatabaseAsync(CancellationToken ct);
}

public interface IRedisSessionFactory
{
    IRedisSession GetSharedSession(ConnectionProfile profile);
    IRedisConsoleSession CreateConsoleSession(ConnectionProfile profile);
    Task ReleaseConnectionAsync(Guid profileId);
    Task CloseAllAsync();
}
