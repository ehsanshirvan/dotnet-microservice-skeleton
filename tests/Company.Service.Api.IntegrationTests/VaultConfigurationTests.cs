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
        using var handler = new StubHandler((request, _) =>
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
        using var handler = new StubHandler((_, _) =>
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
        using var handler = new StubHandler((request, _) =>
            request.RequestUri!.AbsolutePath.EndsWith("/auth/approle/login")
                ? Json(HttpStatusCode.OK, "{\"auth\":{\"client_token\":\"" + token + "\"}}")
                : Json(HttpStatusCode.NotFound, """{"errors":["secret path not found"]}"""));
        var provider = new VaultConfigurationProvider(Options(), handler);

        var exception = Assert.Throws<InvalidOperationException>(() => provider.Load());

        Assert.DoesNotContain(token, exception.ToString());
        Assert.DoesNotContain("secret path not found", exception.ToString());
    }

    [Fact]
    public void FailOnErrorFalseReturnsEmptyConfigurationForVaultResponseErrors()
    {
        using var handler = new StubHandler((_, _) =>
            Json(HttpStatusCode.BadGateway, """{"errors":["upstream detail"]}"""));
        var provider = new VaultConfigurationProvider(Options(failOnError: false), handler);

        var exception = Record.Exception(() => provider.Load());

        Assert.Null(exception);
        Assert.Empty(provider.GetChildKeys([], null));
    }

    [Fact]
    public void InvalidLocalOptionsFailEvenWhenFailOnErrorIsFalse()
    {
        var provider = new VaultConfigurationProvider(new VaultOptions
        {
            Enabled = true,
            Address = "not-a-url",
            FailOnError = false
        });

        Assert.Throws<InvalidOperationException>(() => provider.Load());
    }

    [Fact]
    public void DisabledVaultDoesNotMakeNetworkRequests()
    {
        using var handler = new StubHandler((_, _) => throw new InvalidOperationException("Unexpected HTTP request."));
        var provider = new VaultConfigurationProvider(new VaultOptions { Enabled = false }, handler);

        provider.Load();

        Assert.Empty(provider.GetChildKeys([], null));
    }

    [Fact]
    public void BootstrapDoesNotFollowRedirects()
    {
        using var handler = VaultBootstrapHttpClientFactory.CreateHandler();

        var httpClientHandler = Assert.IsType<HttpClientHandler>(handler);
        Assert.False(httpClientHandler.AllowAutoRedirect);
    }

    [Fact]
    public void EnvironmentVariablesOverrideVaultConfiguration()
    {
        const string variable = "VAULT_TEST_Feature__Value";
        var previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, "environment");
        try
        {
            using var handler = SuccessfulVaultHandler("vault");
            var builder = CreateBuilder();
            builder.AddEnvironmentVariables("VAULT_TEST_");
            VaultBootstrapConfiguration.AddHashiCorpVault(builder, handler);

            using var configuration = (ConfigurationRoot)builder.Build();

            Assert.Equal("environment", configuration["Feature:Value"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }

    [Fact]
    public void CommandLineOverridesVaultConfiguration()
    {
        using var handler = SuccessfulVaultHandler("vault");
        var builder = CreateBuilder();
        builder.AddCommandLine(["Feature:Value=command-line"]);
        VaultBootstrapConfiguration.AddHashiCorpVault(builder, handler);

        using var configuration = (ConfigurationRoot)builder.Build();

        Assert.Equal("command-line", configuration["Feature:Value"]);
    }

    [Fact]
    public void EnvironmentAndCommandLineSourcesBothRemainAboveVault()
    {
        const string variable = "VAULT_TEST_Feature__Environment";
        var previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, "environment");
        try
        {
            using var handler = SuccessfulVaultHandler("vault");
            var builder = CreateBuilder();
            builder.AddEnvironmentVariables("VAULT_TEST_");
            builder.AddCommandLine(["Feature:Value=command-line"]);
            VaultBootstrapConfiguration.AddHashiCorpVault(builder, handler);

            using var configuration = (ConfigurationRoot)builder.Build();

            Assert.Equal("environment", configuration["Feature:Environment"]);
            Assert.Equal("command-line", configuration["Feature:Value"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
        }
    }

    private static ConfigurationBuilder CreateBuilder()
    {
        var builder = new ConfigurationBuilder();
        builder.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Vault:Enabled"] = "true",
            ["Vault:Address"] = "https://vault.test",
            ["Vault:RoleId"] = "role",
            ["Vault:SecretId"] = "secret",
            ["Vault:MountPath"] = "secret",
            ["Vault:SecretPath"] = "services/orders",
            ["Vault:KeyPrefix"] = ""
        });
        return builder;
    }

    private static StubHandler SuccessfulVaultHandler(string value) =>
        new((request, _) => request.RequestUri!.AbsolutePath.EndsWith("/auth/approle/login")
            ? Json(HttpStatusCode.OK, """{"auth":{"client_token":"temporary-token"}}""")
            : Json(HttpStatusCode.OK, "{\"data\":{\"data\":{\"Feature\":{\"Value\":\"" + value + "\",\"Environment\":\"vault\"}}}}"));

    private static ConfigurationRoot BuildConfiguration(HttpMessageHandler handler)
    {
        var builder = CreateBuilder();
        VaultBootstrapConfiguration.AddHashiCorpVault(builder, handler);
        return (ConfigurationRoot)builder.Build();
    }

    private static VaultOptions Options(string secretId = "secret", bool failOnError = true) => new()
    {
        Enabled = true,
        Address = "https://vault.test",
        RoleId = "role",
        SecretId = secretId,
        MountPath = "secret",
        SecretPath = "services/orders",
        FailOnError = failOnError
    };

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(send(request, cancellationToken));

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
