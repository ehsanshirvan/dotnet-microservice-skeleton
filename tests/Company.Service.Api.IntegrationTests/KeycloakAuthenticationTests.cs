using System.Security.Claims;
using Company.Service.Api.Authentication;
using Company.Service.Api.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

public sealed class KeycloakAuthenticationTests
{
    private static TokenValidationParameters CreateValidationParameters(SecurityKey key) => new()
    {
        ValidateIssuer = true,
        ValidIssuer = "https://identity.example.com/realms/company",
        ValidateAudience = true,
        ValidAudience = "orders-api",
        ValidateLifetime = true,
        RequireExpirationTime = true,
        RequireSignedTokens = true,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = key,
        ClockSkew = TimeSpan.Zero
    };

    private static string CreateToken(
        SecurityKey key,
        string issuer = "https://identity.example.com/realms/company",
        string audience = "orders-api",
        DateTime? expires = null)
    {
        var now = DateTime.UtcNow;
        var token = new JwtSecurityToken(
            issuer,
            audience,
            [new System.Security.Claims.Claim("sub", "user-123")],
            now.AddMinutes(-10),
            expires ?? now.AddMinutes(5),
            new SigningCredentials(key, SecurityAlgorithms.HmacSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    [Fact]
    public void JwtBearerOptionsUseTypedKeycloakSettingsAndEnforceAllTokenValidation()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Keycloak:Enabled"] = "true",
            ["Keycloak:BaseUrl"] = "https://identity.example.com/auth",
            ["Keycloak:Realm"] = "company",
            ["Keycloak:Audience"] = "orders-api"
        }).Build();
        var services = new ServiceCollection();
        services.AddKeycloakOptions(configuration);
        services.AddKeycloakAuthentication();
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme);

        Assert.Equal("https://identity.example.com/auth/realms/company", options.Authority);
        Assert.Equal("orders-api", options.Audience);
        Assert.True(options.RequireHttpsMetadata);
        Assert.True(options.RefreshOnIssuerKeyNotFound);
        Assert.False(options.MapInboundClaims);
        Assert.True(options.TokenValidationParameters.ValidateIssuerSigningKey);
        Assert.True(options.TokenValidationParameters.ValidateIssuer);
        Assert.True(options.TokenValidationParameters.ValidateAudience);
        Assert.True(options.TokenValidationParameters.ValidateLifetime);
        Assert.True(options.TokenValidationParameters.RequireExpirationTime);
        Assert.True(options.TokenValidationParameters.RequireSignedTokens);
        Assert.Equal("https://identity.example.com/auth/realms/company", options.TokenValidationParameters.ValidIssuer);
        Assert.Equal("orders-api", options.TokenValidationParameters.ValidAudience);
    }

    [Fact]
    public void ValidJwtPassesSignatureIssuerAudienceAndLifetimeValidation()
    {
        var key = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        var token = CreateToken(key);
        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };

        var principal = handler.ValidateToken(token, CreateValidationParameters(key), out _);

        Assert.Equal("user-123", principal.FindFirst("sub")?.Value);
    }

    [Theory]
    [InlineData("https://attacker.example.com/realms/other", "orders-api", false)]
    [InlineData("https://identity.example.com/realms/company", "other-api", false)]
    [InlineData("https://identity.example.com/realms/company", "orders-api", true)]
    public void JwtValidationRejectsInvalidIssuerAudienceOrExpiredTokens(string issuer, string audience, bool expired)
    {
        var key = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        var token = CreateToken(key, issuer, audience,
            expired ? DateTime.UtcNow.AddMinutes(-5) : DateTime.UtcNow.AddMinutes(5));
        var handler = new JwtSecurityTokenHandler();

        Assert.ThrowsAny<SecurityTokenException>(() =>
            handler.ValidateToken(token, CreateValidationParameters(key), out _));
    }

    [Fact]
    public void JwtValidationRejectsAnInvalidSigningKey()
    {
        var signingKey = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        var validationKey = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        var token = CreateToken(signingKey);

        Assert.ThrowsAny<SecurityTokenException>(() =>
            new JwtSecurityTokenHandler().ValidateToken(token, CreateValidationParameters(validationKey), out _));
    }

    [Fact]
    public void AuthorityPreservesProxyPathAndEscapesRealm()
    {
        var options = new KeycloakOptions
        {
            BaseUrl = "https://identity.example.com/auth/",
            Realm = "company realm"
        };

        Assert.Equal("https://identity.example.com/auth/realms/company%20realm", options.Authority);
    }

    [Fact]
    public void DisabledKeycloakDoesNotRequireConnectionSettings()
    {
        var result = new KeycloakOptionsValidator().Validate(Options.DefaultName, new KeycloakOptions());

        Assert.True(result.Succeeded);
    }

    [Theory]
    [InlineData("https://identity.example.com", "company", "api", true)]
    [InlineData("http://identity.example.com", "company", "api", false)]
    [InlineData("https://identity.example.com?mode=1", "company", "api", false)]
    [InlineData("https://identity.example.com", "", "api", false)]
    [InlineData("https://identity.example.com", "company", "", false)]
    public void EnabledKeycloakSettingsAreValidated(string baseUrl, string realm, string audience, bool expected)
    {
        var options = new KeycloakOptions
        {
            Enabled = true,
            BaseUrl = baseUrl,
            Realm = realm,
            Audience = audience
        };

        var result = new KeycloakOptionsValidator().Validate(Options.DefaultName, options);

        Assert.Equal(expected, result.Succeeded);
    }

    [Fact]
    public async Task MapsOnlyConfiguredClientRolesAndDiscardsRealmAndGenericRoleClaims()
    {
        var options = Options.Create(new KeycloakOptions
        {
            ClientId = "orders-api",
            RoleClaimType = "roles"
        });
        var transformation = new KeycloakClaimsTransformation(options);
        var identity = new ClaimsIdentity("Bearer");
        identity.AddClaim(new Claim("realm_access", """{"roles":["reader","shared"]}"""));
        identity.AddClaim(new Claim("roles", "generic-admin"));
        identity.AddClaim(new Claim("resource_access",
            """{"orders-api":{"roles":["writer","shared"]},"billing-ui":{"roles":["administrator"]}}"""));
        var principal = new ClaimsPrincipal(identity);

        await transformation.TransformAsync(principal);

        var roles = identity.FindAll("roles").Select(claim => claim.Value).ToArray();
        Assert.Equal(new[] { "writer", "shared" }, roles);
        Assert.DoesNotContain("reader", roles);
        Assert.DoesNotContain("generic-admin", roles);
        Assert.DoesNotContain("administrator", roles);
    }

    [Fact]
    public async Task IgnoresMalformedOptionalRoleClaims()
    {
        var transformation = new KeycloakClaimsTransformation(
            Options.Create(new KeycloakOptions { ClientId = "orders-api" }));
        var identity = new ClaimsIdentity("Bearer");
        identity.AddClaim(new Claim("roles", "untrusted"));
        identity.AddClaim(new Claim("resource_access", "not-json"));

        var principal = await transformation.TransformAsync(new ClaimsPrincipal(identity));

        Assert.DoesNotContain(principal.Claims, claim => claim.Type == "roles");
    }

    [Fact]
    public async Task DoesNotMapClientRolesWhenClientIdIsNotConfigured()
    {
        var transformation = new KeycloakClaimsTransformation(
            Options.Create(new KeycloakOptions()));
        var identity = new ClaimsIdentity("Bearer");
        identity.AddClaim(new Claim("roles", "generic"));
        identity.AddClaim(new Claim("resource_access",
            """{"orders-api":{"roles":["writer"]}}"""));

        await transformation.TransformAsync(new ClaimsPrincipal(identity));

        Assert.DoesNotContain(identity.Claims, claim => claim.Type == "roles");
    }

    [Fact]
    public async Task DoesNotTransformUnauthenticatedIdentities()
    {
        var transformation = new KeycloakClaimsTransformation(
            Options.Create(new KeycloakOptions { ClientId = "orders-api" }));
        var identity = new ClaimsIdentity();
        identity.AddClaim(new Claim("realm_access", """{"roles":["reader"]}"""));
        identity.AddClaim(new Claim("roles", "generic"));

        await transformation.TransformAsync(new ClaimsPrincipal(identity));

        Assert.Equal("generic", identity.FindFirst("roles")?.Value);
    }
}
