using Company.Service.Api.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Company.Service.Api.Authentication;

public static class KeycloakServiceCollectionExtensions
{
    public static IServiceCollection AddKeycloakAuthentication(this IServiceCollection services)
    {
        services.AddTransient<IClaimsTransformation, KeycloakClaimsTransformation>();
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUserService, CurrentUserService>();
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.ConfigureOptions<KeycloakJwtBearerOptionsSetup>();
        services.AddAuthorization();
        return services;
    }
}

public sealed class KeycloakJwtBearerOptionsSetup : IConfigureNamedOptions<JwtBearerOptions>
{
    private readonly IOptions<KeycloakOptions> _keycloakOptions;

    public KeycloakJwtBearerOptionsSetup(IOptions<KeycloakOptions> keycloakOptions) =>
        _keycloakOptions = keycloakOptions;

    public void Configure(JwtBearerOptions options) =>
        Configure(JwtBearerDefaults.AuthenticationScheme, options);

    public void Configure(string? name, JwtBearerOptions options)
    {
        if (name != JwtBearerDefaults.AuthenticationScheme)
            return;

        var settings = _keycloakOptions.Value;
        if (!settings.Enabled)
            return;

        options.Authority = settings.Authority.TrimEnd('/');
        options.Audience = settings.Audience;
        options.RequireHttpsMetadata = true;
        options.MapInboundClaims = false;
        options.RefreshOnIssuerKeyNotFound = true;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            ValidateIssuer = true,
            ValidIssuer = settings.Authority.TrimEnd('/'),
            ValidateAudience = true,
            ValidAudience = settings.Audience,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            NameClaimType = settings.NameClaimType,
            RoleClaimType = settings.RoleClaimType,
            ClockSkew = TimeSpan.FromMinutes(1)
        };
    }
}
