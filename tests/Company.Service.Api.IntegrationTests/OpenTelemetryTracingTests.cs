using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using Autofac.Extensions.DependencyInjection;
using Company.Service.Api.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

[Collection("API host")]
public sealed class OpenTelemetryTracingTests
{
    [Fact]
    public async Task DisabledTracingStartsTheRealAutofacHostWithoutRegisteringATracerProvider()
    {
        using var settings = new EnvironmentVariableScope(
            new Dictionary<string, string?> { ["OpenTelemetry:Enabled"] = "false" });
        using var factory = new TracingApplicationFactory();

        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/health/live");

        response.EnsureSuccessStatusCode();
        Assert.Null(factory.Services.GetService<TracerProvider>());
    }

    [Fact]
    public async Task RealAutofacKestrelHostRecordsCompletedServerSpanWithW3CParent()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory());
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Application:Name"] = "Test.Service",
            ["OpenTelemetry:Enabled"] = "true",
            ["OpenTelemetry:ServiceVersion"] = "3.2.1",
            ["OpenTelemetry:Environment"] = "Testing",
            ["OpenTelemetry:HttpClientEnabled"] = "false",
            ["OpenTelemetry:AspNetCoreEnabled"] = "true"
        });

        builder.Services.AddServiceLoggingOptions(builder.Configuration, builder.Environment);
        Assert.True(builder.Services.AddOpenTelemetryOptions(builder.Configuration));

        var processor = new InMemoryActivityProcessor();
        builder.Services.AddSingleton<BaseProcessor<Activity>>(processor);
        builder.Services.AddServiceOpenTelemetry();

        await using var application = builder.Build();
        application.MapGet("/health/live", (HttpContext context) =>
            Results.Ok(context.Request.Headers["traceparent"].ToString()));
        await application.StartAsync();

        var server = application.Services.GetRequiredService<IServer>();
        var address = new Uri(server.Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        Assert.NotNull(application.Services.GetRequiredService<TracerProvider>());
        Assert.Contains(processor, application.Services.GetServices<BaseProcessor<Activity>>());

        var parentTraceId = ActivityTraceId.CreateRandom();
        var parentSpanId = ActivitySpanId.CreateRandom();
        var traceParent = $"00-{parentTraceId.ToHexString()}-{parentSpanId.ToHexString()}-01";

        using (var source = new ActivitySource(ServiceActivitySources.Default))
        using (var customActivity = source.StartActivity("test.custom"))
            Assert.NotNull(customActivity);

        // Use a raw TCP request so HttpClient's diagnostic instrumentation cannot
        // inject or replace the explicitly supplied W3C parent context.
        using var tcpClient = new TcpClient();
        await tcpClient.ConnectAsync(address.Host, address.Port);
        await using var stream = tcpClient.GetStream();
        var request = Encoding.ASCII.GetBytes(
            $"GET /health/live HTTP/1.1\\r\\nHost: {address.Host}:{address.Port}\\r\\ntraceparent: {traceParent}\\r\\nConnection: close\\r\\n\\r\\n");
        await stream.WriteAsync(request);
        using var reader = new StreamReader(stream);
        var responseText = await reader.ReadToEndAsync();
        Assert.Contains(traceParent, responseText, StringComparison.Ordinal);
        Assert.True(application.Services.GetRequiredService<IOptions<OpenTelemetryOptions>>().Value.AspNetCoreEnabled);

        var serverSpans = processor.Spans.Where(span => span.Kind == ActivityKind.Server).ToArray();
        Assert.Contains(processor.Spans, span => span.DisplayName == "test.custom");
        Assert.NotEmpty(serverSpans);
        Assert.Contains(
            serverSpans,
            span => span.TraceId == parentTraceId && span.ParentSpanId == parentSpanId);

        AssertResourceIdentity(application.Services);
    }

    [Fact]
    public async Task InvalidEnabledConfigurationRejectsHostStartupWithSanitizedKey()
    {
        using var host = new HostBuilder()
            .UseServiceProviderFactory(new AutofacServiceProviderFactory())
            .ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["OpenTelemetry:Enabled"] = "true",
                    ["OpenTelemetry:SamplingRatio"] = "1.5"
                }))
            .ConfigureServices((context, services) =>
                services.AddOpenTelemetryOptions(context.Configuration))
            .Build();

        var exception = await Assert.ThrowsAnyAsync<Exception>(() => host.StartAsync());

        Assert.Contains("OpenTelemetry:SamplingRatio", exception.ToString());
        Assert.DoesNotContain("1.5", exception.ToString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HttpClientInstrumentationControlsRecordedClientSpans(bool instrumentationEnabled)
    {
        var outboundBuilder = WebApplication.CreateBuilder();
        outboundBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var outboundApplication = outboundBuilder.Build();
        outboundApplication.MapGet("/", () => Results.Ok("fixture"));
        await outboundApplication.StartAsync();

        var server = outboundApplication.Services.GetRequiredService<IServer>();
        var outboundAddress = new Uri(
            server.Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        using var fixtureClient = new HttpClient { BaseAddress = outboundAddress };

        var processor = new InMemoryActivityProcessor();
        using var settings = new EnvironmentVariableScope(new Dictionary<string, string?>
        {
            ["OpenTelemetry:Enabled"] = "true",
            ["OpenTelemetry:AspNetCoreEnabled"] = "false",
            ["OpenTelemetry:HttpClientEnabled"] = instrumentationEnabled.ToString(),
            ["OpenTelemetry:SamplingStrategy"] = "AlwaysOn"
        });
        using var factory = new TracingApplicationFactory(processor, fixtureClient);
        using var client = factory.CreateClient();

        Assert.True(factory.Services.GetRequiredService<IOptions<OpenTelemetryOptions>>().Value.Enabled);
        Assert.Equal(instrumentationEnabled, factory.Services.GetRequiredService<IOptions<OpenTelemetryOptions>>().Value.HttpClientEnabled);
        Assert.NotNull(factory.Services.GetRequiredService<TracerProvider>());
        Assert.Contains(processor, factory.Services.GetServices<BaseProcessor<Activity>>());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var response = await client.GetAsync("/__otel/client", timeout.Token);
        response.EnsureSuccessStatusCode();

        var clientSpans = processor.Spans.Where(span => span.Kind == ActivityKind.Client).ToArray();

        if (instrumentationEnabled)
        {
            Assert.Contains(clientSpans, span =>
                span.Tags.Any(tag => tag.Contains(outboundAddress.Host, StringComparison.OrdinalIgnoreCase))
                && span.Tags.Any(tag => tag.Contains(outboundAddress.Port.ToString(CultureInfo.InvariantCulture))));
        }
        else
        {
            Assert.Empty(clientSpans);
        }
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
    public void ResourceUsesTheCanonicalApplicationIdentityAndHostEnvironment()
    {
        var resource = OpenTelemetryRegistration.CreateResource(
            new OpenTelemetryOptions { ServiceVersion = "3.2.1", Environment = "" },
            new ServiceIdentityOptions { Name = "Canonical.Service" },
            new TestHostEnvironment { EnvironmentName = Environments.Staging })
            .Build();

        Assert.Equal(
            "Canonical.Service",
            resource.Attributes.Single(attribute => attribute.Key == "service.name").Value);
        Assert.Equal(
            "3.2.1",
            resource.Attributes.Single(attribute => attribute.Key == "service.version").Value);
        Assert.Equal(
            Environments.Staging,
            resource.Attributes.Single(attribute => attribute.Key == "deployment.environment.name").Value);
    }

    [Fact]
    public void SerilogUsesNativeTraceFieldsOnlyWhenTracingIsEnabled()
    {
        using var activity = new Activity("request").SetIdFormat(ActivityIdFormat.W3C).Start();
        var enabledDirectory = Path.Combine(Path.GetTempPath(), $"otel-logs-{Guid.NewGuid():N}");
        var disabledDirectory = Path.Combine(Path.GetTempPath(), $"otel-logs-{Guid.NewGuid():N}");

        try
        {
            var enabledSink = new CollectingSink();
            using (var logger = new LoggerConfiguration()
                .ConfigureSerilog(
                    new ServiceLoggingOptions { Directory = enabledDirectory },
                    new ServiceIdentityOptions { Name = "Test.Service" },
                    new TestHostEnvironment { ContentRootPath = enabledDirectory },
                    tracingEnabled: true)
                .WriteTo.Sink(enabledSink)
                .CreateLogger())
            {
                logger.Information("correlated event");
            }

            var enabledEvent = Assert.Single(enabledSink.Events);
            using var enabledWriter = new StringWriter(CultureInfo.InvariantCulture);
            new MessageTemplateTextFormatter(
                SerilogConfiguration.GetOutputTemplate(tracingEnabled: true),
                CultureInfo.InvariantCulture).Format(enabledEvent, enabledWriter);

            Assert.Contains(activity!.TraceId.ToHexString(), enabledWriter.ToString());
            Assert.Contains(activity.SpanId.ToHexString(), enabledWriter.ToString());

            var disabledSink = new CollectingSink();
            using (var logger = new LoggerConfiguration()
                .ConfigureSerilog(
                    new ServiceLoggingOptions { Directory = disabledDirectory },
                    new ServiceIdentityOptions { Name = "Test.Service" },
                    new TestHostEnvironment { ContentRootPath = disabledDirectory },
                    tracingEnabled: false)
                .WriteTo.Sink(disabledSink)
                .CreateLogger())
            {
                logger.Information("uncorrelated output");
            }

            var disabledEvent = Assert.Single(disabledSink.Events);
            using var disabledWriter = new StringWriter(CultureInfo.InvariantCulture);
            new MessageTemplateTextFormatter(
                SerilogConfiguration.GetOutputTemplate(tracingEnabled: false),
                CultureInfo.InvariantCulture).Format(disabledEvent, disabledWriter);

            Assert.DoesNotContain(activity.TraceId.ToHexString(), disabledWriter.ToString());
            Assert.DoesNotContain(activity.SpanId.ToHexString(), disabledWriter.ToString());
        }
        finally
        {
            if (Directory.Exists(enabledDirectory))
                Directory.Delete(enabledDirectory, recursive: true);
            if (Directory.Exists(disabledDirectory))
                Directory.Delete(disabledDirectory, recursive: true);
        }
    }

    private static void AssertResourceIdentity(IServiceProvider services)
    {
        var options = services.GetRequiredService<IOptions<OpenTelemetryOptions>>().Value;
        var identity = services.GetRequiredService<IOptions<ServiceIdentityOptions>>().Value;
        var environment = services.GetRequiredService<IHostEnvironment>();
        var resource = OpenTelemetryRegistration.CreateResource(options, identity, environment).Build();

        Assert.Equal(
            identity.Name,
            resource.Attributes.Single(attribute => attribute.Key == "service.name").Value);
    }

    private sealed class TracingApplicationFactory : WebApplicationFactory<Program>
    {
        private readonly InMemoryActivityProcessor? _processor;
        private readonly HttpClient? _outboundClient;

        public TracingApplicationFactory(
            InMemoryActivityProcessor? processor = null,
            HttpClient? outboundClient = null)
        {
            _processor = processor;
            _outboundClient = outboundClient;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureTestServices(services =>
            {
                if (_processor is not null)
                    services.AddSingleton<BaseProcessor<Activity>>(_processor);

                if (_outboundClient is not null)
                {
                    services.AddSingleton(_outboundClient);
                    services.AddSingleton<IStartupFilter, OutboundCallStartupFilter>();
                }
            });
        }
    }

    private sealed class EnvironmentVariableScope : IDisposable
    {
        private readonly Dictionary<string, string?> _previousValues = new(StringComparer.Ordinal);

        public EnvironmentVariableScope(IDictionary<string, string?> settings)
        {
            foreach (var (key, value) in settings)
            {
                var environmentKey = key.Replace(":", "__", StringComparison.Ordinal);
                _previousValues[environmentKey] = Environment.GetEnvironmentVariable(environmentKey);
                Environment.SetEnvironmentVariable(environmentKey, value);
            }
        }

        public void Dispose()
        {
            foreach (var (key, value) in _previousValues)
                Environment.SetEnvironmentVariable(key, value);
        }
    }

    private sealed class OutboundCallStartupFilter(HttpClient client) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
            application =>
            {
                application.Use(async (context, nextMiddleware) =>
                {
                    if (context.Request.Path == "/__otel/client")
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                        timeout.CancelAfter(TimeSpan.FromSeconds(5));
                        using var response = await client.GetAsync("/", timeout.Token);
                        context.Response.StatusCode = (int)response.StatusCode;
                        await context.Response.WriteAsync("client-called", timeout.Token);
                        return;
                    }

                    await nextMiddleware();
                });

                next(application);
            };
    }

    private sealed class InMemoryActivityProcessor : BaseProcessor<Activity>
    {
        private readonly ConcurrentQueue<RecordedSpan> _spans = new();

        public IReadOnlyCollection<RecordedSpan> Spans => _spans.ToArray();

        public override void OnEnd(Activity data)
        {
            _spans.Enqueue(new RecordedSpan(
                data.Source.Name,
                data.DisplayName,
                data.Kind,
                data.TraceId,
                data.SpanId,
                data.ParentSpanId,
                data.TagObjects.Select(tag => $"{tag.Key}={tag.Value}").ToArray()));
        }
    }

    private sealed record RecordedSpan(
        string SourceName,
        string DisplayName,
        ActivityKind Kind,
        ActivityTraceId TraceId,
        ActivitySpanId SpanId,
        ActivitySpanId ParentSpanId,
        IReadOnlyList<string> Tags);

    private sealed class CollectingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];

        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "IntegrationTests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } =
            new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
