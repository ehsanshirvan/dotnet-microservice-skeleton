using System.Net;
using System.Net.Sockets;
using System.Text;
using Company.Service.Infrastructure.Secrets;
using Microsoft.AspNetCore.Builder;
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
    public async Task BootstrapDoesNotForwardCredentialToRedirectDestination()
    {
        using var vaultListener = new TcpListener(IPAddress.Loopback, 0);
        using var destinationListener = new TcpListener(IPAddress.Loopback, 0);
        vaultListener.Start();
        destinationListener.Start();

        var vaultPort = ((IPEndPoint)vaultListener.LocalEndpoint).Port;
        var destinationPort = ((IPEndPoint)destinationListener.LocalEndpoint).Port;

        var vaultRequest = Task.Run(async () =>
        {
            using var connection = await vaultListener.AcceptTcpClientAsync();
            using var stream = connection.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync())) { }

            var redirect = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 302 Found\r\nLocation: http://127.0.0.1:{destinationPort}/redirect-target\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(redirect);
        });

        var destinationRequest = Task.Run(async () =>
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                using var connection = await destinationListener.AcceptTcpClientAsync(timeout.Token);
                using var stream = connection.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync())) { }

                var response = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(response);
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        });

        using var client = VaultBootstrapHttpClientFactory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{vaultPort}/v1/auth/approle/login");
        request.Headers.Add("X-Vault-Token", "credential-that-must-not-be-forwarded");

        using var result = await client.SendAsync(request);
        await vaultRequest;
        var wasForwarded = await destinationRequest;

        Assert.Equal(HttpStatusCode.Redirect, result.StatusCode);
        Assert.False(wasForwarded);
    }

    [Fact]
    public void VaultOverridesAppSettingsWhenNoHigherPrioritySourceIsSet()
    {
        var contentRoot = CreateHostContentRoot();
        try
        {
            using var handler = SuccessfulVaultHandler("vault");
            var builder = CreateHostBuilder(contentRoot);
            VaultBootstrapConfiguration.AddHashiCorpVault(builder.Configuration, handler);

            using var app = builder.Build();

            Assert.Equal("vault", app.Configuration["Feature:Value"]);
            Assert.Equal("vault", app.Configuration["Feature:Environment"]);
        }
        finally
        {
            Directory.Delete(contentRoot, recursive: true);
        }
    }

    [Fact]
    public void EnvironmentVariablesOverrideVaultInRealWebApplicationBuilder()
    {
        const string variable = "Feature__Value";
        var previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, "environment");
        var contentRoot = CreateHostContentRoot();
        try
        {
            using var handler = SuccessfulVaultHandler("vault");
            var builder = CreateHostBuilder(contentRoot);
            VaultBootstrapConfiguration.AddHashiCorpVault(builder.Configuration, handler);

            using var app = builder.Build();

            Assert.Equal("environment", app.Configuration["Feature:Value"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
            Directory.Delete(contentRoot, recursive: true);
        }
    }

    [Fact]
    public void CommandLineOverridesVaultInRealWebApplicationBuilder()
    {
        var contentRoot = CreateHostContentRoot();
        try
        {
            using var handler = SuccessfulVaultHandler("vault");
            var builder = CreateHostBuilder(contentRoot, ["--Feature:Value=command-line"]);
            VaultBootstrapConfiguration.AddHashiCorpVault(builder.Configuration, handler);

            using var app = builder.Build();

            Assert.Equal("command-line", app.Configuration["Feature:Value"]);
        }
        finally
        {
            Directory.Delete(contentRoot, recursive: true);
        }
    }

    [Fact]
    public void EnvironmentAndCommandLineBothRemainAboveVaultInRealWebApplicationBuilder()
    {
        const string variable = "Feature__Environment";
        var previous = Environment.GetEnvironmentVariable(variable);
        Environment.SetEnvironmentVariable(variable, "environment");
        var contentRoot = CreateHostContentRoot();
        try
        {
            using var handler = SuccessfulVaultHandler("vault");
            var builder = CreateHostBuilder(contentRoot, ["--Feature:Value=command-line"]);
            VaultBootstrapConfiguration.AddHashiCorpVault(builder.Configuration, handler);

            using var app = builder.Build();

            Assert.Equal("environment", app.Configuration["Feature:Environment"]);
            Assert.Equal("command-line", app.Configuration["Feature:Value"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
            Directory.Delete(contentRoot, recursive: true);
        }
    }

    private static string CreateHostContentRoot()
    {
        var contentRoot = Path.Combine(Path.GetTempPath(), $"vault-bootstrap-{Guid.NewGuid():N}");
        Directory.CreateDirectory(contentRoot);
        File.WriteAllText(Path.Combine(contentRoot, "appsettings.json"), """
        {
          "Vault": {
            "Enabled": true,
            "Address": "https://vault.test",
            "RoleId": "role",
            "SecretId": "secret",
            "MountPath": "secret",
            "SecretPath": "services/orders",
            "KeyPrefix": ""
          },
          "Feature": {
            "Value": "appsettings",
            "Environment": "appsettings"
          }
        }
        """);
        return contentRoot;
    }

    private static WebApplicationBuilder CreateHostBuilder(string contentRoot, string[]? args = null) =>
        WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args ?? [],
            ContentRootPath = contentRoot,
            EnvironmentName = "Production"
        });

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
