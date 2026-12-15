using System.ComponentModel.DataAnnotations;
using Company.Service.Infrastructure.Configuration;

namespace Company.Service.Api.Configuration;

internal sealed class OpenTelemetryOptions
{
    public bool Enabled { get; set; }

    [Required]
    public string ServiceName { get; set; } = "Company.Service.Api";

    public string? OtlpEndpoint { get; set; }

    [Range(0d, 1d)]
    public double TraceSamplingRatio { get; set; } = 1d;
}

internal static class OpenTelemetryOptionsRegistration
{
    internal static void AddOpenTelemetryOptions(
        this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<OpenTelemetryOptions>()
            .BindAtStartup(configuration.GetSection("OpenTelemetry"))
            .ValidateDataAnnotations()
            .Validate(
                options => !options.Enabled
                    || (!string.IsNullOrWhiteSpace(options.OtlpEndpoint)
                        && Uri.TryCreate(options.OtlpEndpoint, UriKind.Absolute, out var endpoint)
                        && (endpoint.Scheme == Uri.UriSchemeHttp || endpoint.Scheme == Uri.UriSchemeHttps)
                        && string.IsNullOrEmpty(endpoint.UserInfo)
                        && string.IsNullOrEmpty(endpoint.Query)
                        && string.IsNullOrEmpty(endpoint.Fragment)),
                "OpenTelemetry:OtlpEndpoint must be an absolute HTTP(S) URL without credentials, query, or fragment when OpenTelemetry is enabled.")
            .ValidateOnStart();
    }
}
