using System.Net;
using System.Reflection;
using Asp.Versioning;
using Company.Service.Api.Configuration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

[Collection("API host")]
public sealed class RateLimitingTests
{
    private const string LimitedPath = "/api/v1/test/rate/limited";
    private const string PolicyPrefix = "RateLimiting:Policies:probe";

    [Fact]
    public async Task ConfiguredEndpointRejectsExcessRequestsButUnmarkedAndOperationalEndpointsRemainAvailable()
    {
        using var settings = new RateLimitTestSettings();
        using var root = new WebApplicationFactory<Program>();
        using var host = root.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(Environments.Development);
            builder.ConfigureTestServices(services =>
                services.AddControllers().PartManager.ApplicationParts.Add(new RateLimitProbePart()));
        });
        using var client = host.CreateClient();

        using var first = await client.GetAsync(LimitedPath);
        using var rejected = await client.GetAsync(LimitedPath);
        using var unmarked = await client.GetAsync("/api/v1/test/rate/unmarked");
        using var unconfigured = await client.GetAsync("/api/v1/test/rate/unconfigured");
        using var live = await client.GetAsync("/health/live");
        using var ready = await client.GetAsync("/health/ready");
        using var swagger = await client.GetAsync("/swagger/index.html");

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.InRange(rejected.Headers.RetryAfter?.Delta?.TotalSeconds ?? 0, 1, 120);
        Assert.Equal(HttpStatusCode.OK, unmarked.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, unconfigured.StatusCode);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal(HttpStatusCode.OK, swagger.StatusCode);
    }

    [Theory]
    [InlineData(null, "5", "PermitLimit")]
    [InlineData("0", "5", "PermitLimit")]
    [InlineData("2", "-1", "WindowSeconds")]
    [InlineData("2", "invalid", "WindowSeconds")]
    public async Task InvalidPolicyReportsTheConfigurationKey(string? permitLimit, string windowSeconds, string invalidKey)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"{PolicyPrefix}:PermitLimit"] = permitLimit,
            [$"{PolicyPrefix}:WindowSeconds"] = windowSeconds
        }).Build();

        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddServiceRateLimiting(configuration);
        using var host = builder.Build();
        var exception = await Record.ExceptionAsync(() => host.StartAsync());

        Assert.NotNull(exception);
        Assert.Contains(invalidKey, exception.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("RateLimiting:Policies:probe", exception.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private sealed class RateLimitTestSettings : IDisposable
    {
        private const string LimitKey = "RateLimiting__Policies__probe__PermitLimit";
        private const string WindowKey = "RateLimiting__Policies__probe__WindowSeconds";
        private readonly string? oldLimit = Environment.GetEnvironmentVariable(LimitKey);
        private readonly string? oldWindow = Environment.GetEnvironmentVariable(WindowKey);

        public RateLimitTestSettings()
        {
            Environment.SetEnvironmentVariable(LimitKey, "1");
            Environment.SetEnvironmentVariable(WindowKey, "120");
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable(LimitKey, oldLimit);
            Environment.SetEnvironmentVariable(WindowKey, oldWindow);
        }
    }

    private sealed class RateLimitProbePart : ApplicationPart, IApplicationPartTypeProvider
    {
        public override string Name => nameof(RateLimitProbeController);
        public IEnumerable<TypeInfo> Types => [typeof(RateLimitProbeController).GetTypeInfo()];
    }
}

[ApiController]
[ApiVersion(1.0)]
[Route("api/v{version:apiVersion}/test/rate")]
public sealed class RateLimitProbeController : ControllerBase
{
    [HttpGet("limited")]
    [EnableRateLimiting("probe")]
    public IActionResult Limited() => Ok();

    [HttpGet("unmarked")]
    public IActionResult Unmarked() => Ok();

    [HttpGet("unconfigured")]
    [EnableRateLimiting("unconfigured-probe")]
    public IActionResult Unconfigured() => Ok();
}
