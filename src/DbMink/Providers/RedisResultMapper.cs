using DbMink.Services;
using StackExchange.Redis;

namespace DbMink.Providers;

public static class RedisResultMapper
{
    public static RedisCommandReply ToReply(RedisResult result)
    {
        if (result is null || result.IsNull) return RedisCommandReply.Null();
        var type = result.Resp2Type;
        if (type == ResultType.Integer || type == ResultType.BigInteger)
            return RedisCommandReply.Num((long)result);
        if (type == ResultType.Error || type == ResultType.BlobError)
            return RedisCommandReply.Err((string?)result ?? "未知错误");
        if (type == ResultType.Array || type == ResultType.Set || type == ResultType.Push || type == ResultType.Map || type == ResultType.Attribute)
        {
            var arr = ToArray(result);
            var items = new List<RedisCommandReply>(arr.Length);
            foreach (var child in arr) items.Add(ToReply(child));
            return RedisCommandReply.Arr(items);
        }
        byte[]? raw = (byte[]?)result;
        if (raw is null) return RedisCommandReply.Null();
        return RedisCommandReply.Simple(RedisValueCodec.DecodeText(raw).Text);
    }

    internal static RedisResult[] ToArray(RedisResult? result)
    {
        if (result is null || result.IsNull) return Array.Empty<RedisResult>();
        return (RedisResult[])result!;
    }

    internal static long ToInt64(RedisResult result) => (long)result;
    internal static string ToStringValue(RedisResult result) => (string?)result ?? "";
    internal static byte[] ToBytes(RedisResult result) => (byte[]?)result ?? Array.Empty<byte>();
}
