using System.Net;
using System.Text;
using Company.Service.Infrastructure.Secrets;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

public sealed class VaultConfigurationTests
{
    [Fact]
    public void LoadsKvV2SecretsAndFlattensNestedKeys()
    {
        var handler = new StubHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/auth/approle/login"))
                return Json(HttpStatusCode.OK, """{"auth":{"client_token":"temporary-token"}}""");

            Assert.Equal("temporary-token", request.Headers.GetValues("X-Vault-Token").Single());
            return Json(HttpStatusCode.OK, """{"data":{"data":{"ConnectionStrings":{"Redis":"redis.internal:6379"},"Feature":{"Enabled":true}},"metadata":{"version":4}}}""");
        });

        using var configuration = BuildConfiguration(handler);

        Assert.Equal("redis.internal:6379", configuration["ConnectionStrings:Redis"]);
        Assert.Equal("True", configuration["Feature:Enabled"]);
        Assert.Null(configuration["metadata:version"]);
    }

    [Fact]
    public void DoesNotExposeCredentialsOrResponseBodyWhenAuthenticationFails()
    {
        const string secretId = "do-not-log-this-secret";
        var handler = new StubHandler((_, _) =>
            Json(HttpStatusCode.Forbidden, """{"errors":["sensitive server detail"]}"""));
        var provider = new VaultConfigurationProvider(Options(secretId), handler);

        var exception = Assert.Throws<InvalidOperationException>(() => provider.Load());

        Assert.DoesNotContain(secretId, exception.ToString());
        Assert.DoesNotContain("sensitive server detail", exception.ToString());
    }

    [Fact]
    public void DoesNotExposeTokenWhenKvPathIsUnavailable()
    {
        const string token = "temporary-token";
        var handler = new StubHandler((request, _) =>
            request.RequestUri!.AbsolutePath.EndsWith("/auth/approle/login")
                ? Json(HttpStatusCode.OK, $$"""{"auth":{"client_token":"{{token}}"}}""")
                : Json(HttpStatusCode.NotFound, """{"errors":["secret path not found"]}"""));
        var provider = new VaultConfigurationProvider(Options(), handler);

        var exception = Assert.Throws<InvalidOperationException>(() => provider.Load());

        Assert.DoesNotContain(token, exception.ToString());
        Assert.DoesNotContain("secret path not found", exception.ToString());
    }

    [Fact]
    public void DisabledVaultDoesNotMakeNetworkRequests()
    {
        var handler = new StubHandler((_, _) => throw new InvalidOperationException("Unexpected HTTP request."));
        var provider = new VaultConfigurationProvider(new VaultOptions { Enabled = false }, handler);

        provider.Load();

        Assert.Empty(provider.GetChildKeys([], null));
    }

    private static IConfigurationRoot BuildConfiguration(HttpMessageHandler handler)
    {
        var initial = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Vault:Enabled"] = "true",
            ["Vault:Address"] = "https://vault.test",
            ["Vault:RoleId"] = "role",
            ["Vault:SecretId"] = "secret",
            ["Vault:MountPath"] = "secret",
            ["Vault:SecretPath"] = "services/orders",
            ["Vault:KeyPrefix"] = ""
        }).Build();

        var provider = new VaultConfigurationProvider(VaultOptions.FromConfiguration(initial), handler);
        var builder = new ConfigurationBuilder();
        builder.Add(initial.AsEnumerable());
        builder.Add(new TestConfigurationSource(provider));
        return builder.Build();
    }

    private static VaultOptions Options(string secretId = "secret") => new()
    {
        Enabled = true,
        Address = "https://vault.test",
        RoleId = "role",
        SecretId = secretId,
        MountPath = "secret",
        SecretPath = "services/orders"
    };

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class TestConfigurationSource(IConfigurationProvider provider) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => provider;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(send(request, cancellationToken));

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}