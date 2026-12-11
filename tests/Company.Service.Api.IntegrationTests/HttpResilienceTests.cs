using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using Autofac.Extensions.DependencyInjection;
using Company.Service.Infrastructure.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Polly.CircuitBreaker;
using Polly.RateLimiting;
using Polly.Timeout;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

public sealed class HttpResilienceTests
{
    private const string First = "first";
    private const string Second = "second";
    private const string FirstPolicy = "ExternalHttp:Clients:first:Resilience:";

    [Fact]
    public async Task DiscoveryBindsTypedClientsByContractAndConfiguredBaseUrl()
    {
        var handler = RepliesWith(HttpStatusCode.OK);
        using var host = CreateHost(handler, RepliesWith(HttpStatusCode.OK), new()
        {
            ["ExternalHttp:Clients:first:BaseUrl"] = "https://first.example.invalid/service"
        });
        await host.StartAsync();

        using var scope = host.Services.CreateScope();
        using var next = host.Services.CreateScope();
        var client = scope.ServiceProvider.GetRequiredService<IFirstClient>();
        Assert.NotSame(client, next.ServiceProvider.GetRequiredService<IFirstClient>());

        using var response = await client.SendAsync(HttpMethod.Get);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("https://first.example.invalid/service/resource", handler.LastUri!.AbsoluteUri);
        Assert.Null(scope.ServiceProvider.GetService<FirstClient>());
    }

    [Fact]
    public async Task ClientOptionsRemainFixedAfterRegistration()
    {
        var handler = RepliesWith(HttpStatusCode.OK);
        var config = new ConfigurationManager();
        AddBaseline(config);
        config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ExternalHttp:Clients:first:BaseUrl"] = "https://first.example.invalid/",
            ["ExternalHttp:Clients:second:BaseUrl"] = "https://second.example.invalid/"
        });
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddExternalServices(config, typeof(FirstClient).Assembly);
        builder.Services.AddHttpClient(First).ConfigurePrimaryHttpMessageHandler(() => handler);
        config["ExternalHttp:Clients:first:BaseUrl"] = "https://changed.example.invalid/";
        using var host = builder.Build();
        await host.StartAsync();
        using var scope = host.Services.CreateScope();
        using var response = await scope.ServiceProvider.GetRequiredService<IFirstClient>().SendAsync(HttpMethod.Get);

        Assert.Equal("https://first.example.invalid/resource", handler.LastUri!.AbsoluteUri);
    }

    [Fact]
    public async Task DefaultRetriedGetUsesExactlyOnePipelineAndPublishesTelemetry()
    {
        var attempts = new ConcurrentQueue<string>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, consumer) =>
        {
            if (instrument.Meter.Name == "Polly" && instrument.Name == "resilience.polly.strategy.events")
                consumer.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<int>((_, _, tags, _) =>
        {
            foreach (var tag in tags)
                if (tag.Key == "event.name" && tag.Value is string value)
                    attempts.Enqueue(value);
        });
        listener.Start();

        var handler = RepliesWith(HttpStatusCode.ServiceUnavailable);
        var logs = new CaptureLogger();
        using var host = CreateHost(handler, RepliesWith(HttpStatusCode.OK), new()
        {
            // Keep the 3-retry default; set zero delay only so the test is fast.
            ["ExternalHttp:Default:RetryDelay"] = "00:00:00",
            ["ExternalHttp:Default:UseJitter"] = "false"
        }, logs);
        await host.StartAsync();
        using var scope = host.Services.CreateScope();
        using var response = await scope.ServiceProvider.GetRequiredService<IFirstClient>().SendAsync(HttpMethod.Get);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(4, handler.Attempts);
        Assert.Contains("OnRetry", attempts);
        Assert.Contains(logs.Messages, message => message.Contains("OnRetry", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    [InlineData("CONNECT")]
    [InlineData("CUSTOM")]
    public async Task UnsafeAndCustomMethodsAreNeverRetried(string method)
    {
        var handler = FailsOnce();
        using var host = CreateHost(handler, handler);
        await host.StartAsync();
        using var scope = host.Services.CreateScope();
        using var response = await scope.ServiceProvider.GetRequiredService<IFirstClient>().SendAsync(new HttpMethod(method));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(1, handler.Attempts);
    }

    [Fact]
    public async Task OverrideChangesOnlyThisClientAndZeroDisablesRetry()
    {
        var first = FailsOnce();
        var second = FailsOnce();
        using var host = CreateHost(first, second, new()
        {
            [$"{FirstPolicy}MaxRetryAttempts"] = "0",
            ["ExternalHttp:Default:RetryDelay"] = "00:00:00",
            ["ExternalHttp:Default:UseJitter"] = "false"
        });
        await host.StartAsync();
        using var scope = host.Services.CreateScope();
        using var failed = await scope.ServiceProvider.GetRequiredService<IFirstClient>().SendAsync(HttpMethod.Get);
        using var recovered = await scope.ServiceProvider.GetRequiredService<ISecondClient>().SendAsync(HttpMethod.Get);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.Equal(1, first.Attempts);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
        Assert.Equal(2, second.Attempts);
    }

    [Fact]
    public async Task PolicyOptOutDoesNotRetryOrSetInfiniteTimeout()
    {
        var handler = FailsOnce();
        using var host = CreateHost(handler, RepliesWith(HttpStatusCode.OK), new()
        {
            ["ExternalHttp:Clients:first:OptOut"] = "true"
        });
        await host.StartAsync();
        using var scope = host.Services.CreateScope();
        var typed = Assert.IsType<FirstClient>(scope.ServiceProvider.GetRequiredService<IFirstClient>());
        using var response = await typed.SendAsync(HttpMethod.Get);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(1, handler.Attempts);
        Assert.Equal(TimeSpan.FromSeconds(30), typed.Timeout);
    }

    [Fact]
    public async Task BreakerStateIsPerClientEvenAtSameOriginAndAcrossResolutions()
    {
        var failing = RepliesWith(HttpStatusCode.ServiceUnavailable);
        var healthy = RepliesWith(HttpStatusCode.OK);
        using var host = CreateHost(failing, healthy, new()
        {
            [$"{FirstPolicy}MinimumThroughput"] = "2",
            [$"{FirstPolicy}MaxRetryAttempts"] = "0",
            [$"{FirstPolicy}BreakDuration"] = "00:01:00"
        });
        await host.StartAsync();
        using var scope = host.Services.CreateScope();
        for (var i = 0; i < 2; i++)
        {
            using var failed = await scope.ServiceProvider.GetRequiredService<IFirstClient>().SendAsync(HttpMethod.Get);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        }

        await Assert.ThrowsAsync<BrokenCircuitException>(() =>
            scope.ServiceProvider.GetRequiredService<IFirstClient>().SendAsync(HttpMethod.Get));
        using var response = await scope.ServiceProvider.GetRequiredService<ISecondClient>().SendAsync(HttpMethod.Get);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, failing.Attempts);
        Assert.Equal(1, healthy.Attempts);
    }

    [Fact]
    public async Task ConcurrencyLimiterRejectsOverflowWithoutQueuingOrSending()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = new ProbeHandler(async (_, cancellationToken) =>
        {
            started.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var host = CreateHost(slow, RepliesWith(HttpStatusCode.OK), new()
        {
            [$"{FirstPolicy}PermitLimit"] = "1"
        });
        await host.StartAsync();
        using var scope = host.Services.CreateScope();
        var first = scope.ServiceProvider.GetRequiredService<IFirstClient>();
        var pending = first.SendAsync(HttpMethod.Get);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.ThrowsAsync<RateLimiterRejectedException>(() => first.SendAsync(HttpMethod.Get));
            using var unrelated = await scope.ServiceProvider.GetRequiredService<ISecondClient>().SendAsync(HttpMethod.Get);
            Assert.Equal(HttpStatusCode.OK, unrelated.StatusCode);
        }
        finally
        {
            release.TrySetResult();
            using var completed = await pending;
        }
        Assert.Equal(1, slow.Attempts);
    }

    [Fact]
    public async Task CallerCancellationIsNotRetried()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new ProbeHandler(async (_, cancellationToken) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var host = CreateHost(handler, RepliesWith(HttpStatusCode.OK));
        await host.StartAsync();
        using var scope = host.Services.CreateScope();
        using var cancellation = new CancellationTokenSource();
        var pending = scope.ServiceProvider.GetRequiredService<IFirstClient>().SendAsync(HttpMethod.Get, cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(1, handler.Attempts);
    }

    [Fact]
    public async Task AttemptTimeoutCancelsAStalledRequest()
    {
        var handler = new ProbeHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var host = CreateHost(handler, RepliesWith(HttpStatusCode.OK), new()
        {
            [$"{FirstPolicy}AttemptTimeout"] = "00:00:00.150",
            [$"{FirstPolicy}MaxRetryAttempts"] = "0"
        });
        await host.StartAsync();
        using var scope = host.Services.CreateScope();

        await Assert.ThrowsAsync<TimeoutRejectedException>(() =>
            scope.ServiceProvider.GetRequiredService<IFirstClient>().SendAsync(HttpMethod.Get));
        Assert.Equal(1, handler.Attempts);
    }

    [Fact]
    public async Task OverallTimeoutAlsoLimitsWaitingBetweenRetries()
    {
        var handler = new ProbeHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(1));
            return Task.FromResult(response);
        });
        using var host = CreateHost(handler, RepliesWith(HttpStatusCode.OK), new()
        {
            [$"{FirstPolicy}TotalTimeout"] = "00:00:00.500",
            [$"{FirstPolicy}AttemptTimeout"] = "00:00:00.500",
            [$"{FirstPolicy}RetryDelay"] = "00:00:00"
        });
        await host.StartAsync();
        using var scope = host.Services.CreateScope();

        await Assert.ThrowsAsync<TimeoutRejectedException>(() =>
            scope.ServiceProvider.GetRequiredService<IFirstClient>().SendAsync(HttpMethod.Get));
        Assert.Equal(1, handler.Attempts);
    }

    internal static void AddBaseline(IConfigurationBuilder configuration) =>
        configuration.AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"));

    private static ProbeHandler FailsOnce() => new((attempt, _) => Task.FromResult(
        new HttpResponseMessage(attempt == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)));

    private static ProbeHandler RepliesWith(HttpStatusCode code) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(code)));

    private static IHost CreateHost(ProbeHandler firstHandler, ProbeHandler secondHandler,
        Dictionary<string, string?>? changes = null, CaptureLogger? logger = null)
    {
        var builder = Host.CreateApplicationBuilder();
        AddBaseline(builder.Configuration);
        builder.ConfigureContainer(new AutofacServiceProviderFactory());
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ExternalHttp:Clients:first:BaseUrl"] = "https://downstream.invalid/",
            ["ExternalHttp:Clients:second:BaseUrl"] = "https://downstream.invalid/"
        });
        if (changes is not null)
            builder.Configuration.AddInMemoryCollection(changes);
        builder.Logging.ClearProviders();
        if (logger is not null)
            builder.Logging.AddProvider(logger);

        builder.Services.AddExternalServices(builder.Configuration, typeof(FirstClient).Assembly);
        builder.Services.AddHttpClient(First).ConfigurePrimaryHttpMessageHandler(() => firstHandler);
        builder.Services.AddHttpClient(Second).ConfigurePrimaryHttpMessageHandler(() => secondHandler);
        return builder.Build();
    }

    public interface IFirstClient
    {
        Task<HttpResponseMessage> SendAsync(HttpMethod method, CancellationToken cancellation = default);
    }

    public interface ISecondClient : IFirstClient;

    public abstract class BaseProbeClient(HttpClient client) : IDisposable
    {
        public TimeSpan Timeout => client.Timeout;

        public async Task<HttpResponseMessage> SendAsync(HttpMethod method, CancellationToken cancellation = default)
        {
            using var request = new HttpRequestMessage(method, "resource");
            return await client.SendAsync(request, cancellation);
        }

        public void Dispose() => client.Dispose();
    }

    [ExternalService(typeof(IFirstClient), First)]
    public sealed class FirstClient(HttpClient client) : BaseProbeClient(client), IFirstClient, IExternalService;

    [ExternalService(typeof(ISecondClient), Second)]
    public sealed class SecondClient(HttpClient client) : BaseProbeClient(client), ISecondClient, IExternalService;

    private sealed class ProbeHandler(Func<int, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        private int attempts;

        public int Attempts => Volatile.Read(ref attempts);
        public Uri? LastUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastUri = request.RequestUri;
            return send(Interlocked.Increment(ref attempts), cancellationToken);
        }
    }

    private sealed class CaptureLogger : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Enqueue(formatter(state, exception));
        public void Dispose() { }
    }
}
