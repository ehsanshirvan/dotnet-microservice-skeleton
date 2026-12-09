using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Company.Service.Api.Configuration;

internal static class RateLimitingConfiguration
{
    internal static void AddServiceRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        var policies = configuration.GetSection("RateLimiting:Policies").GetChildren()
            .Select(policy => (
                Name: policy.Key,
                PermitLimit: ReadPositiveInteger(policy, "PermitLimit"),
                WindowSeconds: ReadPositiveInteger(policy, "WindowSeconds")))
            .ToArray();

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = static (context, _) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter =
                        Math.Max(1, Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                return ValueTask.CompletedTask;
            };

            foreach (var policy in policies)
            {
                options.AddFixedWindowLimiter(policy.Name, limiter =>
                {
                    limiter.PermitLimit = policy.PermitLimit;
                    limiter.Window = TimeSpan.FromSeconds(policy.WindowSeconds);
                    limiter.QueueLimit = 0;
                });
            }
        });
    }

    private static int ReadPositiveInteger(IConfigurationSection policy, string key) =>
        int.TryParse(policy[key], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) && value > 0
            ? value
            : throw new InvalidOperationException($"Configuration '{policy.Path}:{key}' must be a positive integer.");
}
