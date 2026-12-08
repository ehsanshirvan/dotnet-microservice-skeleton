using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Json;
using Asp.Versioning;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

[Collection("API host")]
public sealed class MvcControllerTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task ValidRequestReachesControllerAndReturnsJson()
    {
        using var testHost = CreateHostWithTestController();
        using var client = testHost.CreateClient();
        using var response = await client.PostAsJsonAsync(MvcProbeController.Path, new MvcProbeInput("example"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new MvcProbeInput("example"), await response.Content.ReadFromJsonAsync<MvcProbeInput>());
    }

    [Fact]
    public async Task InvalidInputReturnsDefaultValidationProblem()
    {
        using var testHost = CreateHostWithTestController();
        using var client = testHost.CreateClient();
        using var response = await client.PostAsJsonAsync(MvcProbeController.Path, new MvcProbeInput(null));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.NotNull(problem);
        Assert.True(problem.Errors.TryGetValue(nameof(MvcProbeInput.Name), out var errors));
        Assert.NotEmpty(errors);
    }

    [Fact]
    public async Task NormalHostHasNoTestController()
    {
        using var client = factory.CreateClient();
        using var response = await client.PostAsJsonAsync(MvcProbeController.Path, new MvcProbeInput("example"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private WebApplicationFactory<Program> CreateHostWithTestController() =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddControllers().AddApplicationPart(typeof(MvcProbeController).Assembly)));
}

[ApiController]
[ApiVersion(1.0)]
[Route("api/v{version:apiVersion}/__tests/mvc-probe")]
public sealed class MvcProbeController : ControllerBase
{
    internal const string Path = "api/v1/__tests/mvc-probe";

    [HttpPost]
    public ActionResult<MvcProbeInput> Post(MvcProbeInput input) => Ok(input);
}

public sealed record MvcProbeInput([Required] string? Name);
