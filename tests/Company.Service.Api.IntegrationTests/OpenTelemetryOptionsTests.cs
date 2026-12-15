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
        Assert.Equal("1.0.0", options.ServiceVersion);
        Assert.Equal(OtlpProtocol.Grpc, options.Protocol);
        Assert.Equal(TraceSamplingStrategy.ParentBased, options.SamplingStrategy);
        Assert.Equal(new[] { ServiceActivitySources.Default }, options.ActivitySourceNames);
    }

    [Theory]
    [InlineData("ftp://collector:4317")]
    [InlineData("http://user:password@collector:4317")]
    [InlineData("http://collector:4317?token=secret")]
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
    public void EnabledAcceptsHttpProtobufAndConfigurableSampling()
    {
        using var provider = CreateProvider(new Dictionary<string, string?>
        {
            ["OpenTelemetry:Enabled"] = "true",
            ["OpenTelemetry:OtlpEndpoint"] = "https://collector.example.invalid:4318",
            ["OpenTelemetry:Protocol"] = "HttpProtobuf",
            ["OpenTelemetry:SamplingStrategy"] = "TraceIdRatioBased",
            ["OpenTelemetry:SamplingRatio"] = "0.25",
            ["OpenTelemetry:ServiceVersion"] = "2.3.4",
            ["OpenTelemetry:Environment"] = "Staging",
            ["OpenTelemetry:ActivitySourceNames:0"] = "Company.Service.Api",
            ["OpenTelemetry:ActivitySourceNames:1"] = "Company.Service.Custom"
        });

        var options = provider.GetRequiredService<IOptions<OpenTelemetryOptions>>().Value;

        Assert.True(options.Enabled);
        Assert.Equal(OtlpProtocol.HttpProtobuf, options.Protocol);
        Assert.Equal(TraceSamplingStrategy.TraceIdRatioBased, options.SamplingStrategy);
        Assert.Equal(0.25, options.SamplingRatio);
        Assert.Equal("2.3.4", options.ServiceVersion);
        Assert.Equal("Staging", options.Environment);
        Assert.Equal(new[] { "Company.Service.Api", "Company.Service.Custom" }, options.ActivitySourceNames);
    }

    [Theory]
    [InlineData("-0.1")]
    [InlineData("1.1")]
    public void RejectsSamplingRatiosOutsideZeroAndOne(string ratio)
    {
        using var provider = CreateProvider(new Dictionary<string, string?>
        {
            ["OpenTelemetry:SamplingRatio"] = ratio
        });

        Assert.Throws<OptionsValidationException>(() =>
            provider.GetRequiredService<IOptions<OpenTelemetryOptions>>().Value);
    }

    [Fact]
    public void RejectsEmptyActivitySourceNames()
    {
        using var provider = CreateProvider(new Dictionary<string, string?>
        {
            ["OpenTelemetry:ActivitySourceNames:0"] = ""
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
