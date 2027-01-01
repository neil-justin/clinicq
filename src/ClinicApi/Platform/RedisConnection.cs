using StackExchange.Redis;

namespace ClinicApi.Platform;

/// <summary>
/// Parses a Redis URL or StackExchange.Redis configuration without failing on startup.
/// Redis is optional, so operations fail fast and callers fall back to in-process state instead
/// of letting a paused or unreachable Redis consume the whole request deadline.
/// </summary>
public static class RedisConnection
{
    private const int OperationTimeoutMs = 1000;

    private static ConfigurationOptions ApplyFastFail(ConfigurationOptions options)
    {
        options.AbortOnConnectFail = false;
        options.ConnectTimeout = OperationTimeoutMs;
        options.SyncTimeout = OperationTimeoutMs;
        options.AsyncTimeout = OperationTimeoutMs;
        options.BacklogPolicy = BacklogPolicy.FailFast;
        return options;
    }

    public static ConfigurationOptions Parse(string connection)
    {
        if ((connection.StartsWith("redis://", StringComparison.OrdinalIgnoreCase) ||
             connection.StartsWith("rediss://", StringComparison.OrdinalIgnoreCase)) &&
            Uri.TryCreate(connection, UriKind.Absolute, out var uri))
        {
            var options = new ConfigurationOptions
            {
                Ssl = uri.Scheme == "rediss",
            };
            options.EndPoints.Add(uri.Host, uri.Port > 0 ? uri.Port : 6379);
            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                var parts = uri.UserInfo.Split(':', 2);
                if (parts[0].Length > 0)
                    options.User = Uri.UnescapeDataString(parts[0]);
                if (parts.Length > 1)
                    options.Password = Uri.UnescapeDataString(parts[1]);
            }

            return ApplyFastFail(options);
        }

        return ApplyFastFail(ConfigurationOptions.Parse(connection));
    }
}

/// <summary>Opens the optional Redis connection from configuration when a service first resolves it.</summary>
public sealed class ClinicRedis : IDisposable
{
    public ClinicRedis(IConfiguration configuration)
    {
        var configured = configuration.GetConnectionString("Redis");
        Connection = string.IsNullOrWhiteSpace(configured)
            ? null
            : ConnectionMultiplexer.Connect(RedisConnection.Parse(configured));
    }

    public IConnectionMultiplexer? Connection { get; }

    public void Dispose() => Connection?.Dispose();
}
