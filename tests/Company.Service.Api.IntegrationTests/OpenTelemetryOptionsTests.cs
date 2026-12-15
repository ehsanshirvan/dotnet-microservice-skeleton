using Company.Service.Api.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

public sealed class OpenTelemetryOptionsTests
{
    [Fact]
    public void DisabledByDefaultDoesNotRequireAnExporterEndpoint()
    {
        using var provider = CreateProvider(new Dictionary<string, string?>());
        var options = provider.GetRequiredService<IOptions<OpenTelemetryOptions>>().Value;

        Assert.False(options.Enabled);
        Assert.Equal("Company.Service.Api", options.ServiceName);
    }

    [Theory]
    [InlineData("ftp://collector:4317")]
    [InlineData("http://user:password@collector:4317")]
    [InlineData("http://collector:4317/path?token=secret")]
    [InlineData("not-a-uri")]
    public void EnabledRejectsInvalidExporterEndpoints(string endpoint)
    {
        using var provider = CreateProvider(new Dictionary<string, string?>
        {
            ["OpenTelemetry:Enabled"] = "true",
            ["OpenTelemetry:OtlpEndpoint"] = endpoint
        });

        Assert.Throws<OptionsValidationException>(() =>
            provider.GetRequiredService<IOptions<OpenTelemetryOptions>>().Value);
    }

    [Fact]
    public void EnabledAcceptsAnAbsoluteHttpEndpoint()
    {
        using var provider = CreateProvider(new Dictionary<string, string?>
        {
            ["OpenTelemetry:Enabled"] = "true",
            ["OpenTelemetry:OtlpEndpoint"] = "http://localhost:4317",
            ["OpenTelemetry:TraceSamplingRatio"] = "0.25"
        });

        var options = provider.GetRequiredService<IOptions<OpenTelemetryOptions>>().Value;

        Assert.True(options.Enabled);
        Assert.Equal(0.25, options.TraceSamplingRatio);
    }

    [Theory]
    [InlineData("-0.1")]
    [InlineData("1.1")]
    public void RejectsSamplingRatiosOutsideZeroAndOne(string ratio)
    {
        using var provider = CreateProvider(new Dictionary<string, string?>
        {
            ["OpenTelemetry:TraceSamplingRatio"] = ratio
        });

        Assert.Throws<OptionsValidationException>(() =>
            provider.GetRequiredService<IOptions<OpenTelemetryOptions>>().Value);
    }

    private static ServiceProvider CreateProvider(IDictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddOpenTelemetryOptions(configuration);
        return services.BuildServiceProvider();
    }
}
