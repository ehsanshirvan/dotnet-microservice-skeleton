using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;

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

        var redisOptions = ParseConnectionOptions(connectionString);

        return services.AddStackExchangeRedisCache(options =>
        {
            options.ConfigurationOptions = redisOptions;
            options.InstanceName = instanceName;
        });
    }

    private static ConfigurationOptions ParseConnectionOptions(string connectionString)
    {
        const string message = "ConnectionStrings:Redis must be a valid Redis connection string with an endpoint.";
        ConfigurationOptions options;
        try
        {
            options = ConfigurationOptions.Parse(connectionString);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException)
        {
            // Parser exceptions may contain credentials from the configured input.
            throw new InvalidOperationException(message);
        }

        if (options.EndPoints.Count == 0)
            throw new InvalidOperationException(message);

        return options;
    }
}
