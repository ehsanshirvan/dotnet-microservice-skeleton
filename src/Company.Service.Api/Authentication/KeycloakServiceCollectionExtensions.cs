using Company.Service.Api.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Company.Service.Api.Authentication;

public static class KeycloakServiceCollectionExtensions
{
    public static IServiceCollection AddKeycloakAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IValidateOptions<KeycloakOptions>, KeycloakOptionsValidator>();
        services.AddOptions<KeycloakOptions>().Bind(configuration.GetSection(KeycloakOptions.SectionName)).ValidateOnStart();
        var settings = configuration.GetSection(KeycloakOptions.SectionName).Get<KeycloakOptions>() ?? new KeycloakOptions();
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme);
        if (settings.Enabled)
        {
            services.AddTransient<IClaimsTransformation, KeycloakClaimsTransformation>();
            services.AddAuthentication().AddJwtBearer(options =>
            {
                options.Authority = settings.Authority.TrimEnd('/');
                options.Audience = settings.Audience;
                options.RequireHttpsMetadata = settings.RequireHttpsMetadata;
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = settings.ValidateIssuer,
                    ValidateAudience = settings.ValidateAudience,
                    ValidateLifetime = settings.ValidateLifetime,
                    NameClaimType = settings.NameClaimType,
                    RoleClaimType = settings.RoleClaimType,
                    ClockSkew = TimeSpan.FromMinutes(1)
                };
            });
        }
        services.AddAuthorization();
        return services;
    }
}
