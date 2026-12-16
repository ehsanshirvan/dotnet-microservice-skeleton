using System.Diagnostics;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Company.Service.Api.Configuration;

internal static class OpenTelemetryRegistration
{
    internal static IServiceCollection AddServiceOpenTelemetry(this IServiceCollection services)
    {
        services.AddSingleton<TracerProvider>(serviceProvider =>
        {
            var options = serviceProvider.GetRequiredService<IOptions<OpenTelemetryOptions>>().Value;
            var identity = serviceProvider.GetRequiredService<IOptions<ServiceIdentityOptions>>().Value;
            var environment = serviceProvider.GetRequiredService<IHostEnvironment>();

            var builder = Sdk.CreateTracerProviderBuilder()
                .SetResourceBuilder(CreateResource(options, identity, environment))
                .SetSampler(CreateSampler(options));

            if (options.AspNetCoreEnabled)
            {
                builder.AddAspNetCoreInstrumentation();
                builder.AddSource("Microsoft.AspNetCore", "Microsoft.AspNetCore.Hosting");
            }

            if (options.HttpClientEnabled)
            {
                builder.AddHttpClientInstrumentation();
                builder.AddSource("System.Net.Http");
            }

            builder.AddSource(options.ActivitySourceNames);

            foreach (var processor in serviceProvider.GetServices<BaseProcessor<Activity>>())
                builder.AddProcessor(processor);

            return builder.Build();
        });

        services.AddHostedService<OpenTelemetryStartupService>();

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

internal sealed class OpenTelemetryStartupService(IServiceProvider serviceProvider) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _ = serviceProvider.GetRequiredService<TracerProvider>();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
