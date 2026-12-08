using System.Net;
using System.Reflection;
using System.Text.Json;
using Asp.Versioning;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

[Collection("API host")]
public sealed class ApiVersioningTests
{
    [Theory]
    [InlineData("/api/v1/version-probe", "one")]
    [InlineData("/api/v2/version-probe", "two")]
    public async Task UrlVersionDispatchesToMatchingAction(string path, string version)
    {
        using var root = new WebApplicationFactory<Program>();
        using var app = WithVersionProbe(root);
        using var client = app.CreateClient();

        var body = await client.GetStringAsync(path);

        Assert.Equal(version, body);
    }

    [Theory]
    [InlineData("/api/v3/version-probe")]
    [InlineData("/api/version-probe?api-version=1")]
    public async Task UnsupportedOrMissingUrlVersionReturnsNotFound(string path)
    {
        using var root = new WebApplicationFactory<Program>();
        using var app = WithVersionProbe(root);
        using var client = app.CreateClient();

        using var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("v1", "v2")]
    [InlineData("v2", "v1")]
    public async Task DevelopmentOpenApiDocumentUsesOnlyRequestedVersion(string selected, string other)
    {
        using var root = new WebApplicationFactory<Program>();
        using var app = WithVersionProbe(root);
        using var client = app.CreateClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync($"/swagger/{selected}/swagger.json"));
        var paths = document.RootElement.GetProperty("paths");

        Assert.True(paths.TryGetProperty($"/api/{selected}/version-probe", out _));
        Assert.False(paths.TryGetProperty($"/api/{other}/version-probe", out _));
        Assert.False(paths.TryGetProperty("/health/live", out _));
        Assert.Contains($"{selected}/swagger.json", await client.GetStringAsync("/swagger/index.js"));
    }

    private static WebApplicationFactory<Program> WithVersionProbe(WebApplicationFactory<Program> root) =>
        root.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(Environments.Development);
            builder.ConfigureTestServices(services =>
                services.AddControllers().PartManager.ApplicationParts.Add(new VersionProbePart()));
        });

    private sealed class VersionProbePart : ApplicationPart, IApplicationPartTypeProvider
    {
        public override string Name => nameof(VersionProbeController);
        public IEnumerable<TypeInfo> Types => [typeof(VersionProbeController).GetTypeInfo()];
    }
}

[ApiController]
[ApiVersion(1.0)]
[ApiVersion(2.0)]
[Route("api/v{version:apiVersion}/version-probe")]
public sealed class VersionProbeController : ControllerBase
{
    [HttpGet]
    [MapToApiVersion(1.0)]
    public string One() => "one";

    [HttpGet]
    [MapToApiVersion(2.0)]
    public string Two() => "two";
}
