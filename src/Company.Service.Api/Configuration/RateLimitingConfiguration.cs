using Company.Service.Infrastructure.Configuration;
using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Company.Service.Api.Configuration;

internal static class RateLimitingConfiguration
{
    internal static void AddServiceRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ServiceRateLimitOptions>()
            .BindAtStartup(configuration.GetSection("RateLimiting"), binder => binder.ErrorOnUnknownConfiguration = true)
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<ServiceRateLimitOptions>, ServiceRateLimitOptionsValidator>();

        services.AddRateLimiter(_ => { });
        services.AddOptions<RateLimiterOptions>().Configure<IOptions<ServiceRateLimitOptions>>((options, configured) =>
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

            foreach (var (name, policy) in configured.Value.Policies)
            {
                options.AddFixedWindowLimiter(name, limiter =>
                {
                    limiter.PermitLimit = policy.PermitLimit;
                    limiter.Window = TimeSpan.FromSeconds(policy.WindowSeconds);
                    limiter.QueueLimit = 0;
                });
            }
        });
    }

}

internal sealed class ServiceRateLimitOptions
{
    public Dictionary<string, FixedWindowPolicyOptions> Policies { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

internal sealed class FixedWindowPolicyOptions
{
    public int PermitLimit { get; set; }
    public int WindowSeconds { get; set; }
}

internal sealed class ServiceRateLimitOptionsValidator : IValidateOptions<ServiceRateLimitOptions>
{
    public ValidateOptionsResult Validate(string? name, ServiceRateLimitOptions options)
    {
        var errors = new List<string>();
        foreach (var (policy, limits) in options.Policies)
        {
            if (limits.PermitLimit <= 0)
                errors.Add($"Configuration 'RateLimiting:Policies:{policy}:PermitLimit' must be a positive integer.");
            if (limits.WindowSeconds <= 0)
                errors.Add($"Configuration 'RateLimiting:Policies:{policy}:WindowSeconds' must be a positive integer.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
