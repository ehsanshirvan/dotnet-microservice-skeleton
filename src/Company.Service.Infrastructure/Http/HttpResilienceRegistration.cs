using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;
using Polly.RateLimiting;

namespace Company.Service.Infrastructure.Http;

internal static class HttpResilienceRegistration
{
    internal static void AddExternalHttpResilience(this IHttpClientBuilder client)
    {
        client.AddResilienceHandler("external-http", (pipeline, context) =>
        {
            var options = context.ServiceProvider.GetRequiredService<IOptions<ExternalHttpOptions>>().Value;
            var clientOptions = options.Clients[client.Name];
            if (clientOptions.OptOut)
                return;

            var policy = options.Default.Apply(clientOptions.Resilience);
            pipeline.AddTimeout(policy.TotalTimeout);
            pipeline.AddConcurrencyLimiter(policy.PermitLimit, queueLimit: 0);
            if (policy.MaxRetryAttempts > 0)
            {
                var retry = new HttpRetryStrategyOptions
                {
                    MaxRetryAttempts = policy.MaxRetryAttempts,
                    Delay = policy.RetryDelay,
                    BackoffType = policy.BackoffType,
                    UseJitter = policy.UseJitter
                };
                var shouldHandleTransientFailure = retry.ShouldHandle;
                retry.ShouldHandle = arguments =>
                    IsSafeToRetry(arguments.Context.GetRequestMessage()?.Method)
                        ? shouldHandleTransientFailure(arguments)
                        : ValueTask.FromResult(false);
                pipeline.AddRetry(retry);
            }
            pipeline.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
            {
                FailureRatio = policy.FailureRatio,
                MinimumThroughput = policy.MinimumThroughput,
                SamplingDuration = policy.SamplingDuration,
                BreakDuration = policy.BreakDuration
            });
            pipeline.AddTimeout(policy.AttemptTimeout);
        });
    }

    private static bool IsSafeToRetry(HttpMethod? method) =>
        method == HttpMethod.Get || method == HttpMethod.Head ||
        method == HttpMethod.Options || method == HttpMethod.Trace;
}
