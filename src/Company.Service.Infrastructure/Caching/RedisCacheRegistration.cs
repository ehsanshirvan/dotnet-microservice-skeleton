using Company.Service.Infrastructure.Configuration;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Company.Service.Infrastructure.Caching;

public static class RedisCacheRegistration
{
    public static IServiceCollection AddServiceRedisCache(this IServiceCollection services, IConfiguration configuration)
    {
        var cacheSection = configuration.GetSection("RedisCache");
        var connectionSection = configuration.GetSection("ConnectionStrings");
        if (!cacheSection.GetSection(nameof(RedisSettings.InstanceName)).Exists()
            && !connectionSection.GetSection(nameof(ConnectionOptions.Redis)).Exists())
            return services;

        services.AddOptions<ConnectionOptions>().BindAtStartup(connectionSection);
        services.AddOptions<RedisSettings>()
            .BindAtStartup(cacheSection)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<RedisSettings>, RedisSettingsValidator>();

        services.AddStackExchangeRedisCache(_ => { });
        services.AddOptions<RedisCacheOptions>().Configure<IOptions<RedisSettings>, IOptions<ConnectionOptions>>(
            (options, settings, connections) =>
            {
                options.ConfigurationOptions = ConfigurationOptions.Parse(connections.Value.Redis!);
                options.InstanceName = settings.Value.InstanceName;
            });
        return services;
    }

    private sealed class ConnectionOptions
    {
        public string? Redis { get; set; }
    }

    private sealed class RedisSettings
    {
        public string? InstanceName { get; set; }
    }

    private sealed class RedisSettingsValidator(IOptions<ConnectionOptions> connections) : IValidateOptions<RedisSettings>
    {
        public ValidateOptionsResult Validate(string? name, RedisSettings options)
        {
            var connection = connections.Value.Redis;
            if (string.IsNullOrWhiteSpace(connection) || string.IsNullOrWhiteSpace(options.InstanceName))
                return ValidateOptionsResult.Fail("Configure both ConnectionStrings:Redis and RedisCache:InstanceName to enable Redis caching.");

            const string error = "ConnectionStrings:Redis must be a valid Redis connection string with an endpoint.";
            try
            {
                return ConfigurationOptions.Parse(connection).EndPoints.Count == 0
                    ? ValidateOptionsResult.Fail(error)
                    : ValidateOptionsResult.Success;
            }
            catch (Exception exception) when (exception is ArgumentException or FormatException)
            {
                // Parser exceptions may contain credentials from the configured input.
                return ValidateOptionsResult.Fail(error);
            }
        }
    }
}
