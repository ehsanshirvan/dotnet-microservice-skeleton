using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Company.Service.Api.Configuration;

internal static class OpenTelemetryRegistration
{
    internal static IServiceCollection AddServiceOpenTelemetry(
        this IServiceCollection services,
        OpenTelemetryOptions options)
    {
        if (!options.Enabled)
            return services;

        services.AddSingleton<OpenTelemetryResourceDetector>();

        services.AddOpenTelemetry()
            .ConfigureResource(resource =>
                resource.AddDetector(serviceProvider =>
                    serviceProvider.GetRequiredService<OpenTelemetryResourceDetector>()))
            .WithTracing(tracing =>
            {
                tracing.SetSampler(CreateSampler(options));

                if (options.AspNetCoreEnabled)
                    tracing.AddAspNetCoreInstrumentation();

                if (options.HttpClientEnabled)
                    tracing.AddHttpClientInstrumentation();

                tracing.AddSource(options.ActivitySourceNames);

                tracing.AddOtlpExporter(exporter =>
                {
                    exporter.Endpoint = new Uri(options.OtlpEndpoint!, UriKind.Absolute);
                    exporter.Protocol = options.Protocol switch
                    {
                        OtlpProtocol.Grpc => OtlpExportProtocol.Grpc,
                        OtlpProtocol.HttpProtobuf => OtlpExportProtocol.HttpProtobuf,
                        _ => throw new InvalidOperationException("Unsupported OTLP protocol.")
                    };
                    exporter.TimeoutMilliseconds = options.ExporterTimeoutSeconds * 1000;
                });
            });

        return services;
    }

    internal static Sampler CreateSampler(OpenTelemetryOptions options) =>
        options.SamplingStrategy switch
        {
            TraceSamplingStrategy.AlwaysOn => new AlwaysOnSampler(),
            TraceSamplingStrategy.AlwaysOff => new AlwaysOffSampler(),
            TraceSamplingStrategy.TraceIdRatioBased => new TraceIdRatioBasedSampler(options.SamplingRatio),
            TraceSamplingStrategy.ParentBased =>
                new ParentBasedSampler(new TraceIdRatioBasedSampler(options.SamplingRatio)),
            _ => throw new InvalidOperationException("Unsupported trace sampling strategy.")
        };
}

internal sealed class OpenTelemetryResourceDetector : IResourceDetector
{
    private readonly IOptions<OpenTelemetryOptions> _options;
    private readonly IOptions<ServiceIdentityOptions> _application;
    private readonly IHostEnvironment _environment;

    public OpenTelemetryResourceDetector(
        IOptions<OpenTelemetryOptions> options,
        IOptions<ServiceIdentityOptions> application,
        IHostEnvironment environment)
    {
        _options = options;
        _application = application;
        _environment = environment;
    }

    public Resource Detect()
    {
        var environmentName = string.IsNullOrWhiteSpace(_options.Value.Environment)
            ? _environment.EnvironmentName
            : _options.Value.Environment;

        return ResourceBuilder.CreateEmpty()
            .AddService(_application.Value.Name, serviceVersion: _options.Value.ServiceVersion)
            .AddAttributes(
            [
                new KeyValuePair<string, object>("deployment.environment.name", environmentName)
            ])
            .Build();
    }
}
