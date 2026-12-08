using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Asp.Versioning;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Newtonsoft.Json;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

[Collection("API host")]
public sealed class NewtonsoftJsonTests
{
    private const string Path = "/api/v1/test/newtonsoft";

    [Fact]
    public async Task ControllerBindsAndWritesNewtonsoftPropertyNames()
    {
        using var root = new WebApplicationFactory<Program>();
        using var host = WithProbe(root);
        using var client = host.CreateClient();
        using var body = new StringContent("""{"wire_name":"example"}""", Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(Path, body);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("example", json.RootElement.GetProperty("wire_name").GetString());
        Assert.False(json.RootElement.TryGetProperty("value", out _));
    }

    [Fact]
    public async Task MalformedControllerJsonStillReturnsValidationProblem()
    {
        using var root = new WebApplicationFactory<Program>();
        using var host = WithProbe(root);
        using var client = host.CreateClient();
        using var body = new StringContent("""{"wire_name":""", Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(Path, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task DevelopmentSwaggerUsesTheControllerJsonContract()
    {
        using var root = new WebApplicationFactory<Program>();
        using var host = WithProbe(root);
        using var client = host.CreateClient();
        using var json = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"));

        Assert.True(json.RootElement.GetProperty("paths").TryGetProperty(Path, out _));
        var properties = json.RootElement.GetProperty("components").GetProperty("schemas")
            .GetProperty(nameof(NewtonsoftProbeRequest)).GetProperty("properties");
        Assert.True(properties.TryGetProperty("wire_name", out _));
        Assert.False(properties.TryGetProperty("value", out _));
    }

    [Fact]
    public void MinimalApiOptionsStillUseSystemTextJson()
    {
        using var host = new WebApplicationFactory<Program>();
        var options = host.Services.GetRequiredService<IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value;
        using var json = JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(
            new NewtonsoftProbeRequest { Value = "example" }, options.SerializerOptions));

        Assert.Equal("example", json.RootElement.GetProperty("value").GetString());
        Assert.False(json.RootElement.TryGetProperty("wire_name", out _));
    }

    private static WebApplicationFactory<Program> WithProbe(WebApplicationFactory<Program> root) =>
        root.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(Environments.Development);
            builder.ConfigureTestServices(services =>
                services.AddControllers().PartManager.ApplicationParts.Add(new ProbePart()));
        });

    private sealed class ProbePart : ApplicationPart, IApplicationPartTypeProvider
    {
        public override string Name => nameof(NewtonsoftProbeController);
        public IEnumerable<TypeInfo> Types => [typeof(NewtonsoftProbeController).GetTypeInfo()];
    }
}

public sealed class NewtonsoftProbeRequest
{
    [JsonProperty("wire_name")]
    public string? Value { get; init; }
}

[ApiController]
[ApiVersion(1.0)]
[Route("api/v{version:apiVersion}/test/newtonsoft")]
public sealed class NewtonsoftProbeController : ControllerBase
{
    [HttpPost]
    public ActionResult<NewtonsoftProbeRequest> Post(NewtonsoftProbeRequest input) => Ok(input);
}
