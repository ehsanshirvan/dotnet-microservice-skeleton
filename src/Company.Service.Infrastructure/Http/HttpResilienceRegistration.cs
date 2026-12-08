using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Polly;

namespace Company.Service.Infrastructure.Http;

public static class HttpResilienceRegistration
{
    /// <summary>Adds an explicit timeout and retry budget to this outbound HTTP client only.</summary>
    public static IHttpClientBuilder AddServiceHttpResilience(
        this IHttpClientBuilder client,
        TimeSpan totalTimeout,
        TimeSpan attemptTimeout,
        int maxRetries,
        TimeSpan retryDelay)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentOutOfRangeException.ThrowIfLessThan(attemptTimeout, TimeSpan.FromMilliseconds(10));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(attemptTimeout, totalTimeout);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(totalTimeout, TimeSpan.FromDays(1));
        ArgumentOutOfRangeException.ThrowIfNegative(maxRetries);
        ArgumentOutOfRangeException.ThrowIfLessThan(retryDelay, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(retryDelay, totalTimeout);

        client.ConfigureHttpClient(http => http.Timeout = Timeout.InfiniteTimeSpan);
        client.AddResilienceHandler("service-outbound", pipeline =>
        {
            pipeline.AddTimeout(totalTimeout);
            if (maxRetries > 0)
            {
                var retry = new HttpRetryStrategyOptions
                {
                    MaxRetryAttempts = maxRetries,
                    Delay = retryDelay,
                    BackoffType = DelayBackoffType.Exponential,
                    UseJitter = true
                };
                var shouldHandleTransientFailure = retry.ShouldHandle;
                retry.ShouldHandle = arguments =>
                    IsSafeToRetry(arguments.Context.GetRequestMessage()?.Method)
                        ? shouldHandleTransientFailure(arguments)
                        : ValueTask.FromResult(false);
                pipeline.AddRetry(retry);
            }

            pipeline.AddTimeout(attemptTimeout);
        });
        return client;
    }

    private static bool IsSafeToRetry(HttpMethod? method) =>
        method == HttpMethod.Get || method == HttpMethod.Head ||
        method == HttpMethod.Options || method == HttpMethod.Trace;
}
