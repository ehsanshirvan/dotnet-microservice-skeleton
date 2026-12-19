using IdempotentAPI.Cache.DistributedCache.Extensions.DependencyInjection;
using IdempotentAPI.Core;
using IdempotentAPI.DistributedAccessLock.Abstractions;
using IdempotentAPI.DistributedAccessLock.RedLockNet;
using IdempotentAPI.Extensions.DependencyInjection;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using RedLockNet;
using RedLockNet.SERedis;
using RedLockNet.SERedis.Configuration;
using StackExchange.Redis;

namespace Company.Service.Api.Configuration;

public static class IdempotencyRegistration
{
    public static IServiceCollection AddServiceIdempotency(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IValidateOptions<ServiceIdempotencyOptions>, ServiceIdempotencyOptionsValidator>();
        services.AddOptions<ServiceIdempotencyOptions>()
            .BindConfiguration(ServiceIdempotencyOptions.SectionName)
            .ValidateOnStart();

        if (!configuration.GetValue<bool>($"{ServiceIdempotencyOptions.SectionName}:{nameof(ServiceIdempotencyOptions.Enabled)}"))
            return services;

        if (!services.Any(descriptor => descriptor.ServiceType == typeof(IDistributedCache)))
            throw new InvalidOperationException("Idempotency is enabled but no IDistributedCache is registered. Configure Redis before enabling Idempotency.");

        services.AddIdempotentAPI();
        services.AddSingleton<IIdempotencyOptions>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<ServiceIdempotencyOptions>>().Value;
            return new IdempotencyOptions
            {
                HeaderKeyName = options.HeaderKeyName,
                ExpiresInMilliseconds = options.RetentionPeriod.TotalMilliseconds,
                DistributedCacheKeysPrefix = options.DistributedCacheKeysPrefix,
                CacheOnlySuccessResponses = options.CacheOnlySuccessResponses,
                IsIdempotencyOptional = options.IsIdempotencyOptional,
                DistributedLockTimeoutMilli = options.DistributedLockTimeout.TotalMilliseconds
            };
        });
        services.AddIdempotentAPIUsingDistributedCache();

        // Resolve lazily on the first idempotent request; startup validation never opens a Redis connection.
        services.AddSingleton<IDistributedLockFactory>(provider =>
        {
            var redisOptions = provider.GetRequiredService<IOptions<RedisCacheOptions>>().Value;
            var connectionOptions = redisOptions.ConfigurationOptions?.Clone() ?? ConfigurationOptions.Parse(redisOptions.Configuration!);
            connectionOptions.AbortOnConnectFail = false;
            var multiplexer = ConnectionMultiplexer.Connect(connectionOptions);
            return RedLockFactory.Create([new RedLockMultiplexer(multiplexer)]);
        });
        services.AddSingleton<IDistributedAccessLockProvider, RedLockNetDistributedAccessLockProvider>();
        return services;
    }
}