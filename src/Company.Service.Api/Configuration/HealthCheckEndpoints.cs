using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace Company.Service.Api.Configuration;

internal static class HealthCheckEndpoints
{
    internal static void MapServiceHealthChecks(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHealthChecks("/health/live", new HealthCheckOptions
        {
            Predicate = static _ => false
        });

        endpoints.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = static check => check.Tags.Contains("ready")
        });
    }
}
