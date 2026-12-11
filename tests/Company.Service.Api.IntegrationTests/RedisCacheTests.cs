using Company.Service.Infrastructure.Caching;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

[Collection("API host")]
public sealed class RedisCacheTests
{
    [Fact]
    public void NoRedisSettingsLeaveCacheUnregistered()
    {
        using var environment = new RedisTestEnvironment(null, null);
        using var testFactory = new WebApplicationFactory<Program>();

        Assert.Null(testFactory.Services.GetService<IDistributedCache>());
    }

    [Fact]
    public void ConfiguredHostResolvesRedisCacheWithoutConnectingAtStart()
    {
        const string connection = "redis.example.invalid:6379";
        const string prefix = "integration-test:";
        using var environment = new RedisTestEnvironment(connection, prefix);
        using var testFactory = new WebApplicationFactory<Program>();

        var services = testFactory.Services;
        var cache = services.GetRequiredService<IDistributedCache>();
        var options = services.GetRequiredService<IOptions<RedisCacheOptions>>().Value;

        Assert.IsAssignableFrom<RedisCache>(cache);
        Assert.Same(cache, services.GetRequiredService<IDistributedCache>());
        var redisOptions = Assert.IsType<StackExchange.Redis.ConfigurationOptions>(options.ConfigurationOptions);
        var endpoint = Assert.IsType<System.Net.DnsEndPoint>(Assert.Single(redisOptions.EndPoints));
        Assert.Equal("redis.example.invalid", endpoint.Host);
        Assert.Equal(6379, endpoint.Port);
        Assert.Equal(prefix, options.InstanceName);
    }

    [Theory]
    [InlineData("redis.example.invalid:6379", null)]
    [InlineData(null, "integration-test:")]
    [InlineData("redis.example.invalid:6379", " ")]
    public async Task RejectsIncompleteSettings(string? connectionString, string? instanceName)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:Redis"] = connectionString,
                ["RedisCache:InstanceName"] = instanceName
            }).Build();

        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddServiceRedisCache(configuration);
        using var host = builder.Build();
        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains("Configure both ConnectionStrings:Redis and RedisCache:InstanceName", exception.Message);
    }

    [Theory]
    [InlineData("redis.example.invalid:6379,password=example-only-secret,not-a-valid-option=1")]
    [InlineData("password=example-only-secret")]
    public async Task RejectsMalformedOrEndpointFreeSettingsWithoutLeakingCredentials(string connectionString)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:Redis"] = connectionString,
                ["RedisCache:InstanceName"] = "integration-test:"
            }).Build();

        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddServiceRedisCache(configuration);
        using var host = builder.Build();
        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains("must be a valid Redis connection string with an endpoint", exception.Message);
        Assert.DoesNotContain("example-only-secret", exception.ToString());
    }
    // These are startup settings read by the top-level WebApplication builder.
    // The API host xUnit collection serializes all tests that start this process-wide host.
    private sealed class RedisTestEnvironment : IDisposable
    {
        private const string ConnectionKey = "ConnectionStrings__Redis";
        private const string PrefixKey = "RedisCache__InstanceName";
        private readonly string? originalConnection = Environment.GetEnvironmentVariable(ConnectionKey);
        private readonly string? originalPrefix = Environment.GetEnvironmentVariable(PrefixKey);

        public RedisTestEnvironment(string? connection, string? prefix)
        {
            Environment.SetEnvironmentVariable(ConnectionKey, connection);
            Environment.SetEnvironmentVariable(PrefixKey, prefix);
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable(ConnectionKey, originalConnection);
            Environment.SetEnvironmentVariable(PrefixKey, originalPrefix);
        }
    }
}
