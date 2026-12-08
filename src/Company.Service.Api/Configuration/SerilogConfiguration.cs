using Serilog;
using Serilog.Events;

namespace Company.Service.Api.Configuration;

internal static class SerilogConfiguration
{
    private const string RequestLoggingSourceContext = "Serilog.AspNetCore.RequestLoggingMiddleware";

    public static LoggerConfiguration ConfigureSerilog(
        this LoggerConfiguration loggerConfiguration,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        var minimumLevel = Enum.TryParse<LogEventLevel>(
            configuration["Logging:MinimumLevel"],
            ignoreCase: true,
            out var configuredLevel)
            ? configuredLevel
            : environment.IsDevelopment()
                ? LogEventLevel.Debug
                : LogEventLevel.Information;

        var configuredDirectory = configuration["Logging:Directory"] ?? "Logs";
        var logDirectory = Path.IsPathRooted(configuredDirectory)
            ? configuredDirectory
            : Path.Combine(environment.ContentRootPath, configuredDirectory);

        var retainedFileCount = int.TryParse(
            configuration["Logging:RetainedFileCountLimit"],
            out var configuredRetention) && configuredRetention > 0
            ? configuredRetention
            : 30;

        const string outputTemplate =
            "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [{SourceContext}] {Message:lj}{NewLine}{Exception}";

        return loggerConfiguration
            .MinimumLevel.Is(minimumLevel)
            .Enrich.FromLogContext()
            .Enrich.WithProperty(
                "Application",
                configuration["Application:Name"] ?? "Company.Service.Api")
            .WriteTo.Console(outputTemplate: outputTemplate)
            .WriteTo.Logger(sink => sink
                .Filter.ByExcluding(IsRequestLog)
                .Filter.ByExcluding(IsErrorLog)
                .WriteTo.File(
                    Path.Combine(logDirectory, "application-.log"),
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: retainedFileCount,
                    shared: true,
                    outputTemplate: outputTemplate))
            .WriteTo.Logger(sink => sink
                .Filter.ByIncludingOnly(IsRequestLog)
                .WriteTo.File(
                    Path.Combine(logDirectory, "requests-.log"),
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: retainedFileCount,
                    shared: true,
                    outputTemplate: outputTemplate))
            .WriteTo.Logger(sink => sink
                .Filter.ByIncludingOnly(IsErrorLog)
                .WriteTo.File(
                    Path.Combine(logDirectory, "errors-.log"),
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: retainedFileCount,
                    shared: true,
                    outputTemplate: outputTemplate));
    }

    private static bool IsRequestLog(LogEvent logEvent) =>
        logEvent.Properties.TryGetValue("SourceContext", out var sourceContext)
        && sourceContext is ScalarValue { Value: string source }
        && source == RequestLoggingSourceContext;

    private static bool IsErrorLog(LogEvent logEvent) =>
        logEvent.Level >= LogEventLevel.Error || logEvent.Exception is not null;
}
