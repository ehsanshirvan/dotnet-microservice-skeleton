using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Company.Service.Api.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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
                ["OpenTelemetry:Enabled"] = "true",
                ["OpenTelemetry:OtlpEndpoint"] = "http://127.0.0.1:4318"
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
    public async Task AspNetCoreActivityContinuesIncomingW3CTraceContext()
    {
        ActivityContext? serverActivityContext = null;
        ActivitySpanId? serverParentSpanId = null;

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Application:Name"] = "Test.Service",
                ["OpenTelemetry:Enabled"] = "true",
                ["OpenTelemetry:OtlpEndpoint"] = "http://127.0.0.1:1",
                ["OpenTelemetry:Protocol"] = "HttpProtobuf",
                ["OpenTelemetry:ExporterTimeoutSeconds"] = "1"
            })
            .Build();

        using var host = await new HostBuilder()
            .ConfigureWebHost(webHost => webHost
                .UseTestServer()
                .ConfigureServices(services =>
                {
                    var options = services.AddOpenTelemetryOptions(configuration, "Testing");
                    services.AddServiceOpenTelemetry(options);
                })
                .Configure(application => application.Run(async context =>
                {
                    serverActivityContext = Activity.Current?.Context;
                    serverParentSpanId = Activity.Current?.ParentSpanId;
                    await context.Response.WriteAsync("ok");
                })))
            .StartAsync();

        using var client = host.GetTestClient();
        using var parent = new Activity("incoming-request").SetIdFormat(ActivityIdFormat.W3C).Start();
        Assert.NotNull(parent?.Id);
        client.DefaultRequestHeaders.TryAddWithoutValidation("traceparent", parent!.Id);

        using var response = await client.GetAsync("/");
        response.EnsureSuccessStatusCode();

        Assert.True(serverActivityContext.HasValue);
        Assert.Equal(parent.TraceId, serverActivityContext.Value.TraceId);
        Assert.NotEqual(parent.SpanId, serverActivityContext.Value.SpanId);
        Assert.Equal(parent.SpanId, serverParentSpanId);
    }

    [Fact]
    public async Task HttpClientInstrumentationInjectsW3CTraceParentHeader()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        try
        {
            var endpoint = (IPEndPoint)listener.LocalEndpoint;
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Application:Name"] = "Test.Service",
                    ["OpenTelemetry:Enabled"] = "true",
                    ["OpenTelemetry:OtlpEndpoint"] = "http://127.0.0.1:1",
                    ["OpenTelemetry:Protocol"] = "HttpProtobuf",
                    ["OpenTelemetry:ExporterTimeoutSeconds"] = "1",
                    ["OpenTelemetry:AspNetCoreEnabled"] = "false",
                    ["OpenTelemetry:HttpClientEnabled"] = "true"
                })
                .Build();

            using var host = await new HostBuilder()
                .ConfigureServices(services =>
                {
                    var options = services.AddOpenTelemetryOptions(configuration, "Testing");
                    services.AddServiceOpenTelemetry(options);
                })
                .StartAsync();

            var requestTask = Task.Run(async () =>
            {
                using var connection = await listener.AcceptTcpClientAsync();
                await using var stream = connection.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);

                string? receivedTraceParent = null;
                string? line;
                while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync()))
                {
                    if (line.StartsWith("traceparent:", StringComparison.OrdinalIgnoreCase))
                        receivedTraceParent = line["traceparent:".Length..].Trim();
                }

                var response = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok");
                await stream.WriteAsync(response);
                return receivedTraceParent;
            });

            using var client = new HttpClient();
            using var parent = new Activity("outgoing-request").SetIdFormat(ActivityIdFormat.W3C).Start();
            Assert.NotNull(parent?.Id);

            using var response = await client.GetAsync($"http://127.0.0.1:{endpoint.Port}/");
            response.EnsureSuccessStatusCode();

            var receivedTraceParent = await requestTask;
            Assert.False(string.IsNullOrWhiteSpace(receivedTraceParent));
            Assert.True(ActivityContext.TryParse(receivedTraceParent, null, isRemote: true, out var propagatedContext));
            Assert.Equal(parent.TraceId, propagatedContext.TraceId);
            Assert.NotEqual(parent.SpanId, propagatedContext.SpanId);
        }
        finally
        {
            listener.Stop();
        }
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
    public void ResourceIdentityUsesApplicationNameAndConfiguredEnvironment()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Application:Name"] = "Application.ServiceName",
                ["OpenTelemetry:ServiceVersion"] = "3.2.1",
                ["OpenTelemetry:Environment"] = "Staging"
            })
            .Build();
        var services = new ServiceCollection();

        var options = services.AddOpenTelemetryOptions(configuration, Environments.Production);

        Assert.Equal("Application.ServiceName", options.ServiceName);
        Assert.Equal("3.2.1", options.ServiceVersion);
        Assert.Equal("Staging", options.Environment);
    }

    [Fact]
    public void ResourceEnvironmentFallsBackToHostEnvironment()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>())
            .Build();
        var services = new ServiceCollection();

        var options = services.AddOpenTelemetryOptions(configuration, Environments.Staging);

        Assert.Equal(Environments.Staging, options.Environment);
    }

    [Fact]
    public async Task UnavailableExporterEndpointDoesNotPreventHostStartupOrFlush()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Application:Name"] = "Test.Service",
                ["OpenTelemetry:Enabled"] = "true",
                ["OpenTelemetry:OtlpEndpoint"] = "http://127.0.0.1:1",
                ["OpenTelemetry:Protocol"] = "HttpProtobuf",
                ["OpenTelemetry:ExporterTimeoutSeconds"] = "1"
            })
            .Build();

        using var host = new HostBuilder()
            .ConfigureServices((context, services) =>
            {
                services.AddServiceLoggingOptions(configuration, context.HostingEnvironment);
                var options = services.AddOpenTelemetryOptions(configuration, context.HostingEnvironment.EnvironmentName);
                services.AddServiceOpenTelemetry(options);
            })
            .Build();

        await host.StartAsync();

        var tracerProvider = host.Services.GetRequiredService<TracerProvider>();
        using var source = new ActivitySource(ServiceActivitySources.Default);
        using (var activity = source.StartActivity("unavailable-exporter-test"))
            Assert.NotNull(activity);

        tracerProvider.ForceFlush(5000);
        await host.StopAsync();
    }

    private sealed class CollectingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
