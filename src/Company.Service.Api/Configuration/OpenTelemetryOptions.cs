using System.ComponentModel.DataAnnotations;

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
    public string ServiceName { get; set; } = "Company.Service.Api";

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
    internal static OpenTelemetryOptions AddOpenTelemetryOptions(
        this IServiceCollection services,
        IConfiguration configuration,
        string environmentName = "Production")
    {
        var section = configuration.GetSection(OpenTelemetryOptions.SectionName);
        var activitySourcesSection = section.GetSection(nameof(OpenTelemetryOptions.ActivitySourceNames));
        var hasConfiguredActivitySources = activitySourcesSection.GetChildren().Any();

        var snapshot = new OpenTelemetryOptions
        {
            ActivitySourceNames = []
        };

        try
        {
            section.Bind(snapshot);
        }
        catch (InvalidOperationException)
        {
            throw new InvalidOperationException("Configuration 'OpenTelemetry' contains an invalid key or value.");
        }

        if (!hasConfiguredActivitySources)
            snapshot.ActivitySourceNames = [ServiceActivitySources.Default];

        snapshot.ServiceName = configuration["Application:Name"] ?? "Company.Service.Api";
        snapshot.Environment = string.IsNullOrWhiteSpace(snapshot.Environment)
            ? environmentName
            : snapshot.Environment;

        services.AddOptions<OpenTelemetryOptions>()
            .Configure(options =>
            {
                options.Enabled = snapshot.Enabled;
                options.ServiceName = snapshot.ServiceName;
                options.ServiceVersion = snapshot.ServiceVersion;
                options.Environment = snapshot.Environment;
                options.OtlpEndpoint = snapshot.OtlpEndpoint;
                options.Protocol = snapshot.Protocol;
                options.SamplingStrategy = snapshot.SamplingStrategy;
                options.SamplingRatio = snapshot.SamplingRatio;
                options.ExporterTimeoutSeconds = snapshot.ExporterTimeoutSeconds;
                options.AspNetCoreEnabled = snapshot.AspNetCoreEnabled;
                options.HttpClientEnabled = snapshot.HttpClientEnabled;
                options.ActivitySourceNames = snapshot.ActivitySourceNames is null ? [] : [.. snapshot.ActivitySourceNames];
            })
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

        return snapshot;
    }
}
