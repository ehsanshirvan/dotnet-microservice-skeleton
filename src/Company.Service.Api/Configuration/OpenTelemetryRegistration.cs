using System.Diagnostics;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Instrumentation.AspNetCore;
using OpenTelemetry.Instrumentation.Http;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Company.Service.Api.Configuration;

internal static class OpenTelemetryRegistration
{
    internal static IServiceCollection AddServiceOpenTelemetry(this IServiceCollection services)
    {
        // Instrumentation extensions must register their services before the host
        // builds its IServiceProvider. Keep runtime feature switches in options filters.
        services.AddOptions<AspNetCoreTraceInstrumentationOptions>()
            .Configure<IOptions<OpenTelemetryOptions>>((instrumentation, options) =>
                instrumentation.Filter = _ => options.Value.AspNetCoreEnabled);

        services.AddOptions<HttpClientTraceInstrumentationOptions>()
            .Configure<IOptions<OpenTelemetryOptions>>((instrumentation, options) =>
                instrumentation.FilterHttpRequestMessage = _ => options.Value.HttpClientEnabled);

        services.AddOpenTelemetry()
            .WithTracing(tracing =>
                tracing
                    .AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation());

        // These settings only mutate the provider builder and do not add services
        // after the host's service provider has been created.
        services.ConfigureOpenTelemetryTracerProvider((serviceProvider, builder) =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<OpenTelemetryOptions>>().Value;
            var identity = serviceProvider.GetRequiredService<IOptions<ServiceIdentityOptions>>().Value;
            var environment = serviceProvider.GetRequiredService<IHostEnvironment>();

            builder.SetResourceBuilder(CreateResource(options, identity, environment));
            builder.SetSampler(CreateSampler(options));
            builder.AddSource(options.ActivitySourceNames);
            if (options.AspNetCoreEnabled)
                builder.AddSource("Microsoft.AspNetCore", "Microsoft.AspNetCore.Hosting");

            foreach (var processor in serviceProvider.GetServices<BaseProcessor<Activity>>())
                builder.AddProcessor(processor);
        });

        return services;
    }

    internal static ResourceBuilder CreateResource(
        OpenTelemetryOptions options,
        ServiceIdentityOptions identity,
        IHostEnvironment environment) =>
        ResourceBuilder.CreateDefault()
            .AddService(identity.Name, serviceVersion: options.ServiceVersion)
            .AddAttributes(
            [
                new KeyValuePair<string, object>(
                    "deployment.environment.name",
                    string.IsNullOrWhiteSpace(options.Environment)
                        ? environment.EnvironmentName
                        : options.Environment)
            ]);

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
