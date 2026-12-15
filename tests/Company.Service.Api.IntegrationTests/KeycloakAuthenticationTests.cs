using System.Security.Claims;
using Company.Service.Api.Authentication;
using Company.Service.Api.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

public sealed class KeycloakAuthenticationTests
{
    [Fact]
    public void JwtBearerOptionsUseTypedKeycloakSettingsAndEnableSigningKeyRefresh()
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
        Assert.True(options.RefreshOnIssuerKeyNotFound);
        Assert.False(options.MapInboundClaims);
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
            Audience = audience,
            RequireHttpsMetadata = true
        };

        var result = new KeycloakOptionsValidator().Validate(Options.DefaultName, options);

        Assert.Equal(expected, result.Succeeded);
    }

    [Fact]
    public async Task MapsRealmAndOnlyConfiguredClientRolesWithoutDuplicates()
    {
        var options = Options.Create(new KeycloakOptions
        {
            ClientId = "orders-api",
            RoleClaimType = "roles"
        });
        var transformation = new KeycloakClaimsTransformation(options);
        var identity = new ClaimsIdentity("Bearer");
        identity.AddClaim(new Claim("realm_access", """{"roles":["reader","shared"]}"""));
        identity.AddClaim(new Claim("resource_access",
            """{"orders-api":{"roles":["writer","shared"]},"billing-ui":{"roles":["administrator"]}}"""));
        var principal = new ClaimsPrincipal(identity);

        await transformation.TransformAsync(principal);

        var roles = identity.FindAll("roles").Select(claim => claim.Value).ToArray();
        Assert.Equal(new[] { "reader", "shared", "writer" }, roles);
        Assert.DoesNotContain("administrator", roles);
    }

    [Fact]
    public async Task IgnoresMalformedOptionalRoleClaims()
    {
        var transformation = new KeycloakClaimsTransformation(
            Options.Create(new KeycloakOptions { ClientId = "orders-api" }));
        var identity = new ClaimsIdentity("Bearer");
        identity.AddClaim(new Claim("realm_access", "not-json"));
        identity.AddClaim(new Claim("resource_access", """{"orders-api":{"roles":"not-an-array"}}"""));

        var principal = await transformation.TransformAsync(new ClaimsPrincipal(identity));

        Assert.Empty(principal.Claims.Where(claim => claim.Type == "roles"));
    }

    [Fact]
    public async Task DoesNotMapClientRolesWhenClientIdIsNotConfigured()
    {
        var transformation = new KeycloakClaimsTransformation(
            Options.Create(new KeycloakOptions()));
        var identity = new ClaimsIdentity("Bearer");
        identity.AddClaim(new Claim("resource_access", """{"orders-api":{"roles":["writer"]}}"""));

        await transformation.TransformAsync(new ClaimsPrincipal(identity));

        Assert.Empty(identity.FindAll("roles"));
    }

    [Fact]
    public async Task DoesNotTransformUnauthenticatedIdentities()
    {
        var transformation = new KeycloakClaimsTransformation(
            Options.Create(new KeycloakOptions { ClientId = "orders-api" }));
        var identity = new ClaimsIdentity();
        identity.AddClaim(new Claim("realm_access", """{"roles":["reader"]}"""));

        await transformation.TransformAsync(new ClaimsPrincipal(identity));

        Assert.Empty(identity.FindAll("roles"));
    }
}
