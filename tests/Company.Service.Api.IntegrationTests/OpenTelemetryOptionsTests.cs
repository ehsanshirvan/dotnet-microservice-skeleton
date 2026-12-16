using Company.Service.Api.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

public sealed class OpenTelemetryOptionsTests
{
    [Fact]
    public void DisabledByDefaultDoesNotRequireAnExporterOrDestination()
    {
        using var provider = CreateProvider(new Dictionary<string, string?>());
        var options = provider.GetRequiredService<IOptions<OpenTelemetryOptions>>().Value;

        Assert.False(options.Enabled);
        Assert.Equal("1.0.0", options.ServiceVersion);
        Assert.Equal(TraceSamplingStrategy.ParentBased, options.SamplingStrategy);
        Assert.Equal(1d, options.SamplingRatio);
        Assert.Equal(new[] { ServiceActivitySources.Default }, options.ActivitySourceNames);
    }

    [Fact]
    public void DoesNotDuplicateTheConfiguredDefaultActivitySource()
    {
        using var provider = CreateProvider(new Dictionary<string, string?>
        {
            ["OpenTelemetry:ActivitySourceNames:0"] = ServiceActivitySources.Default
        });

        var options = provider.GetRequiredService<IOptions<OpenTelemetryOptions>>().Value;

        Assert.Equal(new[] { ServiceActivitySources.Default }, options.ActivitySourceNames);
    }

    [Fact]
    public void EnabledTracingDoesNotRequireAnExporterEndpoint()
    {
        using var provider = CreateProvider(new Dictionary<string, string?>
        {
            ["OpenTelemetry:Enabled"] = "true"
        });

        var options = provider.GetRequiredService<IOptions<OpenTelemetryOptions>>().Value;

        Assert.True(options.Enabled);
        Assert.Equal("1.0.0", options.ServiceVersion);
    }

    [Fact]
    public void BindsSamplingAndInstrumentationSettingsAtStartup()
    {
        using var provider = CreateProvider(new Dictionary<string, string?>
        {
            ["OpenTelemetry:Enabled"] = "true",
            ["OpenTelemetry:SamplingStrategy"] = "TraceIdRatioBased",
            ["OpenTelemetry:SamplingRatio"] = "0.25",
            ["OpenTelemetry:ServiceVersion"] = "2.3.4",
            ["OpenTelemetry:Environment"] = "Staging",
            ["OpenTelemetry:HttpClientEnabled"] = "false",
            ["OpenTelemetry:ActivitySourceNames:0"] = "Company.Service.Api",
            ["OpenTelemetry:ActivitySourceNames:1"] = "Company.Service.Custom"
        });

        var options = provider.GetRequiredService<IOptions<OpenTelemetryOptions>>().Value;

        Assert.True(options.Enabled);
        Assert.Equal(TraceSamplingStrategy.TraceIdRatioBased, options.SamplingStrategy);
        Assert.Equal(0.25, options.SamplingRatio);
        Assert.Equal("2.3.4", options.ServiceVersion);
        Assert.Equal("Staging", options.Environment);
        Assert.False(options.HttpClientEnabled);
        Assert.Equal(new[] { "Company.Service.Api", "Company.Service.Custom" }, options.ActivitySourceNames);
    }

    [Theory]
    [InlineData("-0.1")]
    [InlineData("1.1")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    public void RejectsInvalidSamplingRatiosWithConfigurationKey(string ratio)
    {
        using var provider = CreateProvider(new Dictionary<string, string?>
        {
            ["OpenTelemetry:SamplingRatio"] = ratio
        });

        var exception = Assert.Throws<OptionsValidationException>(() =>
            provider.GetRequiredService<IOptions<OpenTelemetryOptions>>().Value);

        Assert.Contains("OpenTelemetry:SamplingRatio", exception.Message);
    }

    [Fact]
    public void RejectsEmptyActivitySourceNamesWithConfigurationKey()
    {
        using var provider = CreateProvider(new Dictionary<string, string?>
        {
            ["OpenTelemetry:ActivitySourceNames:0"] = ""
        });

        var exception = Assert.Throws<OptionsValidationException>(() =>
            provider.GetRequiredService<IOptions<OpenTelemetryOptions>>().Value);

        Assert.Contains("OpenTelemetry:ActivitySourceNames", exception.Message);
    }

    private static ServiceProvider CreateProvider(IDictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddOpenTelemetryOptions(configuration);
        return services.BuildServiceProvider();
    }
}
