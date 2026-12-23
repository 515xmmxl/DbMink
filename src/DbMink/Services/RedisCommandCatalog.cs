using System.Globalization;
using System.Text;
using DbMink.Providers;

namespace DbMink.Services;

public static class RedisCommandCatalog
{
    private static readonly (string Command, string Usage)[] Catalog =
    [
        ("APPEND", "APPEND key value"), ("AUTH", "AUTH [username] password"), ("BGSAVE", "BGSAVE"),
        ("CONFIG", "CONFIG GET|SET parameter [value]"), ("DBSIZE", "DBSIZE"), ("DECR", "DECR key"), ("DECRBY", "DECRBY key decrement"),
        ("DEL", "DEL key [key ...]"), ("DISCARD", "DISCARD"), ("EVAL", "EVAL script numkeys [key ...] [arg ...]"), ("EXEC", "EXEC"),
        ("EXISTS", "EXISTS key [key ...]"), ("EXPIRE", "EXPIRE key seconds"), ("EXPIREAT", "EXPIREAT key timestamp"),
        ("FLUSHALL", "FLUSHALL [ASYNC|SYNC]"), ("FLUSHDB", "FLUSHDB [ASYNC|SYNC]"), ("GET", "GET key"), ("GETDEL", "GETDEL key"),
        ("GETEX", "GETEX key [EX seconds | PERSIST]"), ("HDEL", "HDEL key field [field ...]"), ("HEXISTS", "HEXISTS key field"),
        ("HGET", "HGET key field"), ("HGETALL", "HGETALL key"), ("HINCRBY", "HINCRBY key field increment"), ("HKEYS", "HKEYS key"),
        ("HLEN", "HLEN key"), ("HMGET", "HMGET key field [field ...]"), ("HSCAN", "HSCAN key cursor [MATCH pattern] [COUNT count]"),
        ("HSET", "HSET key field value [field value ...]"), ("HSETNX", "HSETNX key field value"), ("HVALS", "HVALS key"),
        ("INCR", "INCR key"), ("INCRBY", "INCRBY key increment"), ("INFO", "INFO [section]"), ("KEYS", "KEYS pattern"),
        ("LASTSAVE", "LASTSAVE"), ("LINDEX", "LINDEX key index"), ("LINSERT", "LINSERT key BEFORE|AFTER pivot value"),
        ("LLEN", "LLEN key"), ("LPOP", "LPOP key [count]"), ("LPUSH", "LPUSH key value [value ...]"), ("LRANGE", "LRANGE key start stop"),
        ("LREM", "LREM key count element"), ("LSET", "LSET key index value"), ("LTRIM", "LTRIM key start stop"),
        ("MGET", "MGET key [key ...]"), ("MONITOR", "MONITOR"), ("MOVE", "MOVE key db"), ("MSET", "MSET key value [key value ...]"),
        ("MULTI", "MULTI"), ("OBJECT", "OBJECT subcommand [arguments]"), ("PERSIST", "PERSIST key"), ("PEXPIRE", "PEXPIRE key milliseconds"),
        ("PING", "PING [message]"), ("PTTL", "PTTL key"), ("RANDOMKEY", "RANDOMKEY"), ("RENAME", "RENAME key newkey"),
        ("RENAMENX", "RENAMENX key newkey"), ("RPOP", "RPOP key [count]"), ("RPUSH", "RPUSH key value [value ...]"),
        ("SADD", "SADD key member [member ...]"), ("SCAN", "SCAN cursor [MATCH pattern] [COUNT count] [TYPE type]"),
        ("SCARD", "SCARD key"), ("SELECT", "SELECT index"), ("SET", "SET key value [EX seconds] [PX ms] [NX|XX] [KEEPTTL]"),
        ("SETEX", "SETEX key seconds value"), ("SETNX", "SETNX key value"), ("SISMEMBER", "SISMEMBER key member"),
        ("SMEMBERS", "SMEMBERS key"), ("SMOVE", "SMOVE source destination member"), ("SORT", "SORT key [LIMIT offset count]"),
        ("SPOP", "SPOP key [count]"), ("SRANDMEMBER", "SRANDMEMBER key [count]"), ("SREM", "SREM key member [member ...]"),
        ("SSCAN", "SSCAN key cursor [MATCH pattern] [COUNT count]"), ("STRLEN", "STRLEN key"),
        ("TYPE", "TYPE key"), ("TTL", "TTL key"), ("UNLINK", "UNLINK key [key ...]"),
        ("ZADD", "ZADD key [NX|XX] [GT|LT] [CH] score member [score member ...]"), ("ZCARD", "ZCARD key"),
        ("ZCOUNT", "ZCOUNT key min max"), ("ZINCRBY", "ZINCRBY key increment member"), ("ZRANGE", "ZRANGE key start stop [WITHSCORES]"),
        ("ZRANGEBYSCORE", "ZRANGEBYSCORE key min max [WITHSCORES]"), ("ZREM", "ZREM key member [member ...]"), ("ZSCORE", "ZSCORE key member")
    ];

    public static IReadOnlyList<string> CommandNames { get; } = Catalog.Select(c => c.Command).ToArray();

    public static IReadOnlyList<(string Command, string Usage)> Suggest(string input, int max = 8)
    {
        if (max < 1) return Array.Empty<(string, string)>();
        var text = (input ?? "").TrimStart();
        if (text.Any(char.IsWhiteSpace)) return Array.Empty<(string, string)>();
        if (text.Length == 0) return Catalog.Take(max).ToArray();
        return Catalog.Where(c => c.Command.StartsWith(text, StringComparison.OrdinalIgnoreCase))
            .OrderBy(c => c.Command.Length).ThenBy(c => c.Command, StringComparer.Ordinal)
            .Take(max).ToArray();
    }

    public static string FormatReply(RedisCommandReply reply)
    {
        var builder = new StringBuilder();
        WriteReply(builder, reply, 0);
        return builder.ToString();
    }

    private static void WriteReply(StringBuilder builder, RedisCommandReply reply, int depth)
    {
        string pad = new(' ', depth * 2);
        switch (reply.Kind)
        {
            case RedisReplyKind.Integer:
                builder.Append(pad).Append(reply.Integer.ToString(CultureInfo.InvariantCulture));
                break;
            case RedisReplyKind.Nil:
                builder.Append(pad).Append("(nil)（空或键不存在）");
                break;
            case RedisReplyKind.Error:
                builder.Append(pad).Append(reply.Text ?? "未知错误");
                break;
            case RedisReplyKind.Text:
                builder.Append(pad).Append(reply.Text ?? "");
                break;
            case RedisReplyKind.Array:
                var items = reply.Items ?? Array.Empty<RedisCommandReply>();
                if (items.Count == 0) { builder.Append(pad).Append("（空数组）"); break; }
                for (int i = 0; i < items.Count; i++)
                {
                    if (i > 0) builder.Append('\n');
                    string indent = new(' ', depth * 2);
                    builder.Append(indent).Append(i + 1).Append(')');
                    if (items[i].Kind == RedisReplyKind.Array)
                    {
                        builder.Append('\n');
                        WriteReply(builder, items[i], depth + 1);
                    }
                    else builder.Append(' ').Append(FormatReply(items[i]).TrimStart());
                }
                break;
        }
    }
}
