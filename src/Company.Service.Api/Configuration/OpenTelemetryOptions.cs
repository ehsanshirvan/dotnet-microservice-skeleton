using Company.Service.Infrastructure.Configuration;

namespace Company.Service.Api.Configuration;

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

    public string ServiceVersion { get; set; } = "1.0.0";

    public string? Environment { get; set; }

    public TraceSamplingStrategy SamplingStrategy { get; set; } = TraceSamplingStrategy.ParentBased;

    public double SamplingRatio { get; set; } = 1d;

    public bool AspNetCoreEnabled { get; set; } = true;

    public bool HttpClientEnabled { get; set; } = true;

    public string[] ActivitySourceNames { get; set; } = [];
}

public static class ServiceActivitySources
{
    public const string Default = "Company.Service.Api";
}

internal static class OpenTelemetryOptionsRegistration
{
    internal static bool AddOpenTelemetryOptions(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var enabled = string.Equals(
            configuration["OpenTelemetry:Enabled"],
            bool.TrueString,
            StringComparison.OrdinalIgnoreCase);

        services.AddOptions<OpenTelemetryOptions>()
            .BindAtStartup(configuration.GetSection(OpenTelemetryOptions.SectionName))
            .Configure(options =>
            {
                if (options.ActivitySourceNames is not { Length: > 0 })
                    options.ActivitySourceNames = [ServiceActivitySources.Default];
            })
            .Validate(
                options => !string.IsNullOrWhiteSpace(options.ServiceVersion),
                "OpenTelemetry:ServiceVersion must be a non-empty value.")
            .Validate(
                options => Enum.IsDefined(options.SamplingStrategy),
                "OpenTelemetry:SamplingStrategy must be a supported sampling strategy.")
            .Validate(
                options => double.IsFinite(options.SamplingRatio)
                    && options.SamplingRatio is >= 0d and <= 1d,
                "OpenTelemetry:SamplingRatio must be between 0 and 1.")
            .Validate(
                options => options.ActivitySourceNames is { Length: > 0 }
                    && options.ActivitySourceNames.All(name => !string.IsNullOrWhiteSpace(name))
                    && options.ActivitySourceNames.Distinct(StringComparer.Ordinal).Count() == options.ActivitySourceNames.Length,
                "OpenTelemetry:ActivitySourceNames must contain unique, non-empty source names.")
            .ValidateOnStart();

        return enabled;
    }
}
