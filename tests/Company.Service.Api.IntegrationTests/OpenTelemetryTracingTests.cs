using System.Diagnostics;
using Company.Service.Api.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

public sealed class OpenTelemetryTracingTests
{
    [Fact]
    public void DisabledRegistrationDoesNotAddATracerProvider()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OpenTelemetry:Enabled"] = "false"
            })
            .Build();
        var services = new ServiceCollection();

        var options = services.AddOpenTelemetryOptions(configuration);
        services.AddServiceOpenTelemetry(options);

        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(TracerProvider));
    }

    [Fact]
    public void EnabledRegistrationAddsATracerProvider()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OpenTelemetry:Enabled"] = "true"
            })
            .Build();
        var services = new ServiceCollection();

        var options = services.AddOpenTelemetryOptions(configuration);
        services.AddServiceOpenTelemetry(options);

        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(TracerProvider));
    }

    [Theory]
    [InlineData("AlwaysOn", typeof(AlwaysOnSampler))]
    [InlineData("AlwaysOff", typeof(AlwaysOffSampler))]
    [InlineData("TraceIdRatioBased", typeof(TraceIdRatioBasedSampler))]
    [InlineData("ParentBased", typeof(ParentBasedSampler))]
    public void CreatesTheConfiguredSamplingStrategy(string strategy, Type samplerType)
    {
        var sampler = OpenTelemetryRegistration.CreateSampler(new OpenTelemetryOptions
        {
            SamplingStrategy = Enum.Parse<TraceSamplingStrategy>(strategy),
            SamplingRatio = 0.35
        });

        Assert.IsType(samplerType, sampler);
    }

    [Fact]
    public void ActivitySourceCreatesParentAndChildSpansWithSharedTraceId()
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == ServiceActivitySources.Default,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);

        using var source = new ActivitySource(ServiceActivitySources.Default);
        using var parent = source.StartActivity("parent", ActivityKind.Server);
        using var child = source.StartActivity("child", ActivityKind.Internal);

        Assert.NotNull(parent);
        Assert.NotNull(child);
        Assert.Equal(parent!.TraceId, child!.TraceId);
        Assert.Equal(parent.SpanId, child.ParentSpanId);
    }

    [Fact]
    public void ParsesW3CTraceParentForDistributedContextPropagation()
    {
        const string traceParent = "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01";

        var parsed = ActivityContext.TryParse(traceParent, null, isRemote: true, out var context);

        Assert.True(parsed);
        Assert.Equal("4bf92f3577b34da6a3ce929d0e0e4736", context.TraceId.ToHexString());
        Assert.Equal("00f067aa0ba902b7", context.SpanId.ToHexString());
        Assert.True(context.TraceFlags.HasFlag(ActivityTraceFlags.Recorded));
    }

    [Fact]
    public void SerilogEnricherAddsTraceAndSpanIdsFromCurrentActivity()
    {
        using var activity = new Activity("request").SetIdFormat(ActivityIdFormat.W3C).Start();
        var sink = new CollectingSink();
        using var logger = new LoggerConfiguration()
            .Enrich.With(new TraceContextLogEnricher())
            .WriteTo.Sink(sink)
            .CreateLogger();

        logger.Information("correlated event");

        var logEvent = Assert.Single(sink.Events);
        Assert.Equal(activity!.TraceId.ToHexString(), ((ScalarValue)logEvent.Properties["TraceId"]).Value);
        Assert.Equal(activity.SpanId.ToHexString(), ((ScalarValue)logEvent.Properties["SpanId"]).Value);
    }

    [Fact]
    public void UnavailableExporterEndpointDoesNotThrowDuringProviderFlush()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OpenTelemetry:Enabled"] = "true",
                ["OpenTelemetry:OtlpEndpoint"] = "http://127.0.0.1:1",
                ["OpenTelemetry:Protocol"] = "HttpProtobuf",
                ["OpenTelemetry:ExporterTimeoutSeconds"] = "1"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        var options = services.AddOpenTelemetryOptions(configuration);
        services.AddSingleton<IOptions<ServiceIdentityOptions>>(Options.Create(new ServiceIdentityOptions
        {
            Name = "Test.Service"
        }));
        services.AddSingleton<IHostEnvironment>(new TestHostEnvironment());
        services.AddServiceOpenTelemetry(options);

        using var provider = services.BuildServiceProvider();
        var tracerProvider = provider.GetRequiredService<TracerProvider>();
        using var source = new ActivitySource(ServiceActivitySources.Default);
        using (var activity = source.StartActivity("unavailable-exporter-test"))
            Assert.NotNull(activity);

        tracerProvider.ForceFlush(5000);
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "Test.Service";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class CollectingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
