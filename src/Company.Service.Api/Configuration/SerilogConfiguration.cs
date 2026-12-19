using Serilog;
using Serilog.Events;
using Serilog.Formatting.Json;

namespace Company.Service.Api.Configuration;

internal static class SerilogConfiguration
{
    private const string RequestLoggingSourceContext = "Serilog.AspNetCore.RequestLoggingMiddleware";

    public static LoggerConfiguration ConfigureSerilog(
        this LoggerConfiguration loggerConfiguration,
        ServiceLoggingOptions logging,
        ServiceIdentityOptions application,
        IHostEnvironment environment,
        bool tracingEnabled = false)
    {
        var logDirectory = Path.IsPathRooted(logging.Directory)
            ? logging.Directory
            : Path.Combine(environment.ContentRootPath, logging.Directory);

        // Keep structured JSON files separate from any legacy text logs in the base directory.
        var jsonLogDirectory = Path.Combine(logDirectory, "Json");
        var outputTemplate = GetOutputTemplate(tracingEnabled);

        loggerConfiguration
            .MinimumLevel.Is(logging.MinimumLevel)
            .Enrich.FromLogContext()
            .Enrich.WithProperty("Application", application.Name);

        if (tracingEnabled)
        {
            loggerConfiguration.Enrich.With(new ActivityTraceEnricher());
        }

        return loggerConfiguration
            .WriteTo.Console(outputTemplate: outputTemplate)
            .WriteTo.Logger(sink => sink
                .Filter.ByExcluding(IsRequestLog)
                .Filter.ByExcluding(IsErrorLog)
                .WriteTo.File(
                    new JsonFormatter(renderMessage: true),
                    Path.Combine(jsonLogDirectory, "application-.log"),
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: logging.RetainedFileCountLimit,
                    shared: true))
            .WriteTo.Logger(sink => sink
                .Filter.ByIncludingOnly(IsRequestLog)
                .WriteTo.File(
                    new JsonFormatter(renderMessage: true),
                    Path.Combine(jsonLogDirectory, "requests-.log"),
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: logging.RetainedFileCountLimit,
                    shared: true))
            .WriteTo.Logger(sink => sink
                .Filter.ByIncludingOnly(IsErrorLog)
                .WriteTo.File(
                    new JsonFormatter(renderMessage: true),
                    Path.Combine(jsonLogDirectory, "errors-.log"),
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: logging.RetainedFileCountLimit,
                    shared: true));
    }

    internal static string GetOutputTemplate(bool tracingEnabled) => tracingEnabled
        ? "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [{SourceContext}] [{TraceId}/{SpanId}] {Message:lj}{NewLine}{Exception}"
        : "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [{SourceContext}] {Message:lj}{NewLine}{Exception}";

    private static bool IsRequestLog(LogEvent logEvent) =>
        logEvent.Properties.TryGetValue("SourceContext", out var sourceContext)
        && sourceContext is ScalarValue { Value: string source }
        && source == RequestLoggingSourceContext;

    private static bool IsErrorLog(LogEvent logEvent) =>
        logEvent.Level >= LogEventLevel.Error || logEvent.Exception is not null;
}
