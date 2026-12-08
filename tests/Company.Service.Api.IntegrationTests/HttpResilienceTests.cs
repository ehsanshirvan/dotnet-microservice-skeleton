using System.Net;
using Company.Service.Infrastructure.Http;
using Microsoft.Extensions.DependencyInjection;
using Polly.Timeout;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

public sealed class HttpResilienceTests
{
    [Fact]
    public async Task OptedInGetRetriesTransientFailure()
    {
        var handler = FailsOnce();
        using var provider = CreateProvider(handler, maxRetries: 1);
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("downstream");
        using var response = await client.GetAsync("http://downstream.invalid/resource");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, handler.Attempts);
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    [InlineData("CONNECT")]
    [InlineData("CUSTOM")]
    public async Task OtherMethodsAreNeverRetried(string method)
    {
        var handler = FailsOnce();
        using var provider = CreateProvider(handler, maxRetries: 1);
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("downstream");
        using var request = new HttpRequestMessage(new HttpMethod(method), "http://downstream.invalid/resource");
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(1, handler.Attempts);
    }

    [Fact]
    public async Task ZeroRetriesUsesOnlyTimeouts()
    {
        var handler = FailsOnce();
        using var provider = CreateProvider(handler, maxRetries: 0);
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("downstream");
        using var response = await client.GetAsync("http://downstream.invalid/resource");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(1, handler.Attempts);
        Assert.Equal(Timeout.InfiniteTimeSpan, client.Timeout);
    }

    [Fact]
    public async Task AnotherNamedClientDoesNotInheritTheOptedInPolicy()
    {
        var protectedHandler = FailsOnce();
        var plainHandler = FailsOnce();
        var services = new ServiceCollection();
        services.AddHttpClient("downstream").ConfigurePrimaryHttpMessageHandler(() => protectedHandler)
            .AddServiceHttpResilience(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5), 1, TimeSpan.Zero);
        services.AddHttpClient("plain").ConfigurePrimaryHttpMessageHandler(() => plainHandler);
        using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IHttpClientFactory>();
        using var optedIn = factory.CreateClient("downstream");
        using var ordinary = factory.CreateClient("plain");

        using var protectedResponse = await optedIn.GetAsync("http://downstream.invalid/resource");
        using var plainResponse = await ordinary.GetAsync("http://downstream.invalid/resource");

        Assert.Equal(HttpStatusCode.OK, protectedResponse.StatusCode);
        Assert.Equal(2, protectedHandler.Attempts);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, plainResponse.StatusCode);
        Assert.Equal(1, plainHandler.Attempts);
        Assert.Equal(TimeSpan.FromSeconds(100), ordinary.Timeout);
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
        using var provider = CreateProvider(handler, maxRetries: 1);
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("downstream");
        using var cancellation = new CancellationTokenSource();
        var pending = client.GetAsync("http://downstream.invalid/resource", cancellation.Token);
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
        using var provider = CreateProvider(handler, maxRetries: 0, attemptTimeout: TimeSpan.FromMilliseconds(150));
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("downstream");

        await Assert.ThrowsAsync<TimeoutRejectedException>(() =>
            client.GetAsync("http://downstream.invalid/resource"));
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
        using var provider = CreateProvider(handler, maxRetries: 1, totalTimeout: TimeSpan.FromMilliseconds(500),
            attemptTimeout: TimeSpan.FromMilliseconds(500));
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient("downstream");

        await Assert.ThrowsAsync<TimeoutRejectedException>(() =>
            client.GetAsync("http://downstream.invalid/resource"));
        Assert.Equal(1, handler.Attempts);
    }

    private static ProbeHandler FailsOnce() => new((attempt, _) => Task.FromResult(
        new HttpResponseMessage(attempt == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)));

    private static ServiceProvider CreateProvider(
        ProbeHandler handler, int maxRetries, TimeSpan? attemptTimeout = null,
        TimeSpan? totalTimeout = null)
    {
        var services = new ServiceCollection();
        services.AddHttpClient("downstream").ConfigurePrimaryHttpMessageHandler(() => handler)
            .AddServiceHttpResilience(totalTimeout ?? TimeSpan.FromSeconds(10),
                attemptTimeout ?? TimeSpan.FromSeconds(5), maxRetries, TimeSpan.Zero);

        return services.BuildServiceProvider();
    }

    private sealed class ProbeHandler(Func<int, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public int Attempts { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(++Attempts, cancellationToken);
    }
}
