using DbMink.Models;
using StackExchange.Redis;

namespace DbMink.Providers;

public static class RedisOptionsBuilder
{
    public static ConfigurationOptions Build(ConnectionProfile profile, int initialDatabase, string? endpointHost = null, int? endpointPort = null)
    {
        if (initialDatabase < 0) throw new ArgumentOutOfRangeException(nameof(initialDatabase));
        int timeoutMs = Math.Max(1, profile.Timeout) * 1000;
        var options = new ConfigurationOptions
        {
            EndPoints = { { endpointHost ?? profile.Host, endpointPort ?? profile.Port } },
            User = string.IsNullOrWhiteSpace(profile.Username) ? null : profile.Username.Trim(),
            Password = string.IsNullOrEmpty(profile.Password) ? null : profile.Password,
            Ssl = profile.Ssl,
            SslHost = profile.Host,
            Protocol = RedisProtocol.Resp2,
            DefaultDatabase = initialDatabase,
            ConnectTimeout = timeoutMs,
            AsyncTimeout = Math.Max(timeoutMs, 15000),
            ConnectRetry = 2,
            KeepAlive = 60,
            AllowAdmin = true
        };
        return options;
    }
}
