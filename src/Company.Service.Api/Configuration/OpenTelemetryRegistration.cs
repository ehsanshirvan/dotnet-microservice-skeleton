using Company.Service.Api.Configuration;
using Microsoft.Extensions.Options;
using OpenTelemetry.Exporter;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Company.Service.Api.Configuration;

internal static class OpenTelemetryRegistration
{
    internal static IServiceCollection AddServiceOpenTelemetry(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        if (!configuration.GetValue<bool>($"{OpenTelemetryOptions.SectionName}:Enabled"))
            return services;

        services.AddOpenTelemetry()
            .WithTracing((serviceProvider, tracing) =>
            {
                var options = serviceProvider.GetRequiredService<IOptions<OpenTelemetryOptions>>().Value;
                var application = serviceProvider.GetRequiredService<IOptions<ServiceIdentityOptions>>().Value;
                var environment = serviceProvider.GetRequiredService<IHostEnvironment>();

                var environmentName = string.IsNullOrWhiteSpace(options.Environment)
                    ? environment.EnvironmentName
                    : options.Environment;

                tracing.ConfigureResource(resource => resource
                    .AddService(application.Name, serviceVersion: options.ServiceVersion)
                    .AddAttributes(
                    [
                        new KeyValuePair<string, object>("deployment.environment.name", environmentName)
                    ]));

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
