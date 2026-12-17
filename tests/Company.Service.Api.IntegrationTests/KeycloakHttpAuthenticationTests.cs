using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using Asp.Versioning;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

[Collection("API host")]
public sealed class KeycloakHttpAuthenticationTests
{
    private const string Issuer = "https://identity.test/realms/test";
    private const string Audience = "test-api";
    private static readonly RSA TrustedRsa = RSA.Create(2048);
    private static readonly RsaSecurityKey TrustedKey = new(TrustedRsa) { KeyId = "trusted-test-key" };

    [Fact]
    public async Task MissingTokenIsRejectedByTheRealBearerPipeline()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/test/keycloak/authenticated");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task InvalidSignatureIssuerAudienceAndExpiredTokensAreRejectedWith401()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        using var untrustedRsa = RSA.Create(2048);
        var invalidSignatureKey = new RsaSecurityKey(untrustedRsa) { KeyId = "untrusted-test-key" };
        var cases = new[]
        {
            CreateToken(key: invalidSignatureKey),
            CreateToken(issuer: "https://attacker.test/realms/other"),
            CreateToken(audience: "another-api"),
            CreateToken(expires: DateTime.UtcNow.AddMinutes(-5)),
            CreateToken(includeExpiration: false)
        };

        foreach (var token in cases)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/test/keycloak/authenticated");
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Fact]
    public async Task ValidTokenWithoutAnAllowedRoleGets403ButAuthenticatedEndpointGets200()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();
        var token = CreateToken();

        using var authenticatedRequest = CreateRequest("/api/v1/test/keycloak/authenticated", token);
        using var authenticatedResponse = await client.SendAsync(authenticatedRequest);
        using var roleRequest = CreateRequest("/api/v1/test/keycloak/role", token);
        using var roleResponse = await client.SendAsync(roleRequest);

        Assert.Equal(HttpStatusCode.OK, authenticatedResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, roleResponse.StatusCode);
    }

    [Fact]
    public async Task OnlyConfiguredApiClientRoleGrantsRoleAuthorization()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var allowedToken = CreateToken(extraClaims:
        [
            new Claim("resource_access", """{"test-api":{"roles":["orders.read"]}}""")
        ]);
        using var allowedRequest = CreateRequest("/api/v1/test/keycloak/role", allowedToken);
        using var allowedResponse = await client.SendAsync(allowedRequest);
        Assert.Equal(HttpStatusCode.OK, allowedResponse.StatusCode);

        var untrustedSources = new[]
        {
            new Claim("realm_access", """{"roles":["orders.read"]}"""),
            new Claim("resource_access", """{"another-client":{"roles":["orders.read"]}}"""),
            new Claim("roles", "orders.read")
        };

        foreach (var claim in untrustedSources)
        {
            var token = CreateToken(extraClaims: [claim]);
            using var request = CreateRequest("/api/v1/test/keycloak/role", token);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Fact]
    public async Task DisabledKeycloakKeepsProtectedEndpointsUnauthorizedWithoutThrowing()
    {
        using var factory = CreateFactory(enabled: false);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/test/keycloak/authenticated");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static WebApplicationFactory<Program> CreateFactory(bool enabled = true) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Keycloak:Enabled"] = enabled.ToString(),
                    ["Keycloak:BaseUrl"] = enabled ? "https://identity.test" : string.Empty,
                    ["Keycloak:Realm"] = enabled ? "test" : string.Empty,
                    ["Keycloak:Audience"] = enabled ? Audience : string.Empty,
                    ["Keycloak:ClientId"] = enabled ? Audience : string.Empty
                }));

            builder.ConfigureTestServices(services =>
            {
                services.AddControllers().PartManager.ApplicationParts.Add(
                    new AssemblyPart(typeof(KeycloakHttpProbeController).Assembly));

                if (enabled)
                {
                    var metadata = new OpenIdConnectConfiguration { Issuer = Issuer };
                    metadata.SigningKeys.Add(TrustedKey);
                    services.PostConfigure<JwtBearerOptions>(
                        JwtBearerDefaults.AuthenticationScheme,
                        options =>
                        {
                            options.ConfigurationManager =
                                new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata);
                            options.TokenValidationParameters.ClockSkew = TimeSpan.Zero;
                        });
                }
            });
        });

    private static HttpRequestMessage CreateRequest(string path, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private static string CreateToken(
        SecurityKey? key = null,
        string issuer = Issuer,
        string audience = Audience,
        DateTime? expires = null,
        IEnumerable<Claim>? extraClaims = null,
        bool includeExpiration = true)
    {
        var now = DateTime.UtcNow;
        var claims = new List<Claim>
        {
            new("sub", "test-user"),
            new("preferred_username", "test-user")
        };
        if (extraClaims is not null)
            claims.AddRange(extraClaims);

        var signingKey = key ?? TrustedKey;
        var token = new JwtSecurityToken(
            issuer,
            audience,
            claims,
            expires.HasValue && expires.Value <= now ? expires.Value.AddMinutes(-1) : now.AddMinutes(-1),
            includeExpiration ? expires ?? now.AddMinutes(5) : null,
            new SigningCredentials(signingKey, SecurityAlgorithms.RsaSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}

[ApiController]
[ApiVersion(1.0)]
[Route("api/v{version:apiVersion}/test/keycloak")]
public sealed class KeycloakHttpProbeController : ControllerBase
{
    [HttpGet("authenticated")]
    [Authorize]
    public IActionResult Authenticated() => Ok();

    [HttpGet("role")]
    [Authorize(Roles = "orders.read")]
    public IActionResult RoleProtected() => Ok();
}
