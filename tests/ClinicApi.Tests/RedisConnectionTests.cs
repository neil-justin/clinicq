using StackExchange.Redis;
using ClinicApi.Platform;

namespace ClinicApi.Tests;

public class RedisConnectionTests
{
    [Fact]
    public void RedissUrl_SetsSslEndpointAndCredentials()
    {
        var options = RedisConnection.Parse("rediss://default:s%40cret@example.upstash.io:6379");

        Assert.True(options.Ssl);
        Assert.False(options.AbortOnConnectFail);
        Assert.Equal(1000, options.ConnectTimeout);
        Assert.Equal(1000, options.SyncTimeout);
        Assert.Equal(1000, options.AsyncTimeout);
        Assert.Equal(BacklogPolicy.FailFast, options.BacklogPolicy);
        Assert.Equal("default", options.User);
        Assert.Equal("s@cret", options.Password);
        Assert.Contains(
            options.EndPoints,
            endpoint => (endpoint?.ToString() ?? string.Empty).EndsWith("example.upstash.io:6379", StringComparison.Ordinal));
    }

    [Fact]
    public void PasswordOnlyUrl_LeavesUserUnset()
    {
        var options = RedisConnection.Parse("redis://:secret@localhost:6380");

        Assert.False(options.Ssl);
        Assert.Equal("secret", options.Password);
        Assert.Contains(
            options.EndPoints,
            endpoint => (endpoint?.ToString() ?? string.Empty).EndsWith("localhost:6380", StringComparison.Ordinal));
    }

    [Fact]
    public void HostAndPortConfig_IsParsed()
    {
        var options = RedisConnection.Parse("redis:6379,password=secret");

        Assert.False(options.AbortOnConnectFail);
        Assert.Equal(1000, options.ConnectTimeout);
        Assert.Equal(1000, options.SyncTimeout);
        Assert.Equal(1000, options.AsyncTimeout);
        Assert.Equal(BacklogPolicy.FailFast, options.BacklogPolicy);
        Assert.Equal("secret", options.Password);
        Assert.Contains(
            options.EndPoints,
            endpoint => (endpoint?.ToString() ?? string.Empty).EndsWith("redis:6379", StringComparison.Ordinal));
    }
}
