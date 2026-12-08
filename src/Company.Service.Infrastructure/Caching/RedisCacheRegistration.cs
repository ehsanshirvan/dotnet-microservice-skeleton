using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Company.Service.Infrastructure.Caching;

public static class RedisCacheRegistration
{
    public static IServiceCollection AddServiceRedisCache(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Redis");
        var instanceName = configuration["RedisCache:InstanceName"];

        if (connectionString is null && instanceName is null)
            return services;

        if (string.IsNullOrWhiteSpace(connectionString) || string.IsNullOrWhiteSpace(instanceName))
            throw new InvalidOperationException(
                "Configure both ConnectionStrings:Redis and RedisCache:InstanceName to enable Redis caching.");

        return services.AddStackExchangeRedisCache(options =>
        {
            options.Configuration = connectionString;
            options.InstanceName = instanceName;
        });
    }
}
