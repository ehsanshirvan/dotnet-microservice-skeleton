using System.ComponentModel.DataAnnotations;
using Company.Service.Infrastructure.Configuration;

namespace Company.Service.Api.Configuration;

internal enum OtlpProtocol
{
    Grpc,
    HttpProtobuf
}

internal enum TraceSamplingStrategy
{
    AlwaysOn,
    AlwaysOff,
    TraceIdRatioBased,
    ParentBased
}

internal sealed class OpenTelemetryOptions
{
    public const string SectionName = "OpenTelemetry";

    public bool Enabled { get; set; }

    [Required]
    public string ServiceVersion { get; set; } = "1.0.0";

    public string? Environment { get; set; }

    public string? OtlpEndpoint { get; set; }

    [EnumDataType(typeof(OtlpProtocol))]
    public OtlpProtocol Protocol { get; set; } = OtlpProtocol.Grpc;

    [EnumDataType(typeof(TraceSamplingStrategy))]
    public TraceSamplingStrategy SamplingStrategy { get; set; } = TraceSamplingStrategy.ParentBased;

    [Range(0d, 1d)]
    public double SamplingRatio { get; set; } = 1d;

    [Range(1, 300)]
    public int ExporterTimeoutSeconds { get; set; } = 10;

    public bool AspNetCoreEnabled { get; set; } = true;

    public bool HttpClientEnabled { get; set; } = true;

    public string[] ActivitySourceNames { get; set; } = [ServiceActivitySources.Default];
}

public static class ServiceActivitySources
{
    public const string Default = "Company.Service.Api";
}

internal static class OpenTelemetryOptionsRegistration
{
    internal static void AddOpenTelemetryOptions(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOptions<OpenTelemetryOptions>()
            .BindAtStartup(configuration.GetSection(OpenTelemetryOptions.SectionName))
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
            .Validate(
                options => options.ActivitySourceNames is { Length: > 0 }
                    && options.ActivitySourceNames.All(name => !string.IsNullOrWhiteSpace(name))
                    && options.ActivitySourceNames.Distinct(StringComparer.Ordinal).Count() == options.ActivitySourceNames.Length,
                "OpenTelemetry:ActivitySourceNames must contain unique, non-empty source names.")
            .ValidateOnStart();
    }
}
