using Company.Service.Api.Configuration;
using IdempotentAPI.Core;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

public sealed class IdempotencyOptionsTests
{
    [Fact]
    public void DisabledIdempotencyDoesNotRequireRedisOrRegisterLibraryServices()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Idempotency:Enabled"] = "false" }).Build();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddServiceIdempotency(configuration);
        using var provider = services.BuildServiceProvider();
        Assert.Null(provider.GetService<IIdempotencyOptions>());
        Assert.Null(provider.GetService<IDistributedCache>());
        Assert.False(provider.GetRequiredService<IOptions<ServiceIdempotencyOptions>>().Value.Enabled);
    }

    [Fact]
    public void EnabledIdempotencyRequiresDistributedCacheRegistration()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Idempotency:Enabled"] = "true" }).Build();
        var exception = Assert.Throws<InvalidOperationException>(() => services.AddServiceIdempotency(configuration));
        Assert.Contains("no IDistributedCache is registered", exception.Message);
    }

    [Fact]
    public void EnabledIdempotencyMapsOptionsAndUsesRegisteredDistributedCache()
    {
        var services = new ServiceCollection();
        services.AddDistributedMemoryCache();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Idempotency:Enabled"] = "true",
            ["Idempotency:HeaderKeyName"] = "Idempotency-Key",
            ["Idempotency:RetentionPeriod"] = "2.00:00:00",
            ["Idempotency:DistributedCacheKeysPrefix"] = "test-service:",
            ["Idempotency:DistributedLockTimeout"] = "00:00:05"
        }).Build();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddServiceIdempotency(configuration);
        using var provider = services.BuildServiceProvider();
        var options = Assert.IsType<IdempotencyOptions>(provider.GetRequiredService<IIdempotencyOptions>());
        Assert.Equal("Idempotency-Key", options.HeaderKeyName);
        Assert.Equal(TimeSpan.FromHours(48).TotalMilliseconds, options.ExpiresInMilliseconds);
        Assert.Equal("test-service:", options.DistributedCacheKeysPrefix);
        Assert.False(options.IsIdempotencyOptional);
        Assert.NotNull(provider.GetRequiredService<IDistributedCache>());
    }

    [Theory]
    [InlineData("Idempotency:HeaderKeyName", " ")]
    [InlineData("Idempotency:RetentionPeriod", "00:00:00")]
    [InlineData("Idempotency:DistributedCacheKeysPrefix", " ")]
    [InlineData("Idempotency:DistributedLockTimeout", "00:00:00")]
    public async Task InvalidOptionsFailAtStartup(string key, string value)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddDistributedMemoryCache();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Idempotency:Enabled"] = "true", [key] = value });
        builder.Services.AddServiceIdempotency(builder.Configuration);
        using var host = builder.Build();
        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
        Assert.Contains(key.Split(':')[1], exception.Message);
    }
}