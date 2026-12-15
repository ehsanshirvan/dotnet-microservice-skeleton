using Company.Service.Api.Authentication;
using Microsoft.Extensions.Options;

namespace Company.Service.Api.Configuration;

public static class KeycloakOptionsRegistration
{
    public static IServiceCollection AddKeycloakOptions(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IValidateOptions<KeycloakOptions>, KeycloakOptionsValidator>();
        services.AddOptions<KeycloakOptions>()
            .Bind(configuration.GetSection(KeycloakOptions.SectionName))
            .ValidateOnStart();

        return services;
    }
}
