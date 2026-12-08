using Company.Service.Infrastructure.Caching;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

[Collection("API host")]
public sealed class RedisCacheTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public void NoRedisSettingsLeaveCacheUnregistered()
    {
        using var testFactory = factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Redis"] = null,
                    ["RedisCache:InstanceName"] = null
                })));

        Assert.Null(testFactory.Services.GetService<IDistributedCache>());
    }

    [Fact]
    public void ConfiguredHostResolvesRedisCacheWithoutConnectingAtStart()
    {
        const string connection = "redis.example.invalid:6379";
        const string prefix = "integration-test:";
        using var testFactory = factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Redis"] = connection,
                    ["RedisCache:InstanceName"] = prefix
                })));

        var services = testFactory.Services;
        var cache = services.GetRequiredService<IDistributedCache>();
        var options = services.GetRequiredService<IOptions<RedisCacheOptions>>().Value;

        Assert.IsType<RedisCache>(cache);
        Assert.Same(cache, services.GetRequiredService<IDistributedCache>());
        Assert.Equal(connection, options.Configuration);
        Assert.Equal(prefix, options.InstanceName);
    }

    [Theory]
    [InlineData("redis.example.invalid:6379", null)]
    [InlineData(null, "integration-test:")]
    [InlineData("redis.example.invalid:6379", " ")]
    public void RejectsIncompleteSettings(string? connectionString, string? instanceName)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:Redis"] = connectionString,
                ["RedisCache:InstanceName"] = instanceName
            }).Build();

        var exception = Assert.Throws<InvalidOperationException>(
            () => new ServiceCollection().AddServiceRedisCache(configuration));

        Assert.Contains("Configure both ConnectionStrings:Redis and RedisCache:InstanceName", exception.Message);
    }
}
