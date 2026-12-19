using System.Diagnostics;
using System.Text.Json;
using Company.Service.Api.Configuration;
using Microsoft.Extensions.Hosting;
using Serilog;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

public sealed class SerilogJsonLoggingTests
{
    private const string RequestLoggingSourceContext = "Serilog.AspNetCore.RequestLoggingMiddleware";
    private const string JsonDirectoryName = "Json";

    [Fact]
    public void WritesOneValidJsonEventPerLineToEachExistingCategoryFile()
    {
        var directory = CreateTemporaryDirectory();

        try
        {
            using (var logger = CreateLogger(directory))
            {
                logger.ForContext("SourceContext", "Company.Service.Worker")
                    .Information("Application event {Sequence}", 17);

                logger.ForContext("SourceContext", RequestLoggingSourceContext)
                    .Information("HTTP {RequestMethod} {StatusCode}", "GET", 200);

                try
                {
                    throw new InvalidOperationException("Synthetic failure for JSON serialization.");
                }
                catch (InvalidOperationException exception)
                {
                    logger.ForContext("SourceContext", "Company.Service.Worker")
                        .Error(exception, "Operation {Operation} failed", "persist");
                }
            }

            var applicationLines = ReadLogLines(directory, "application-*.log");
            var requestLines = ReadLogLines(directory, "requests-*.log");
            var errorLines = ReadLogLines(directory, "errors-*.log");

            var application = Assert.Single(applicationLines);
            var request = Assert.Single(requestLines);
            var error = Assert.Single(errorLines);

            using var applicationJson = JsonDocument.Parse(application);
            using var requestJson = JsonDocument.Parse(request);
            using var errorJson = JsonDocument.Parse(error);

            Assert.Equal("Application event 17", applicationJson.RootElement.GetProperty("RenderedMessage").GetString());
            Assert.Equal("Company.Service.Worker", GetProperty(applicationJson.RootElement, "SourceContext"));
            Assert.Equal("Test.Service", GetProperty(applicationJson.RootElement, "Application"));
            Assert.Equal("HTTP \"GET\" 200", requestJson.RootElement.GetProperty("RenderedMessage").GetString());
            Assert.Equal(RequestLoggingSourceContext, GetProperty(requestJson.RootElement, "SourceContext"));
            Assert.Contains("Synthetic failure for JSON serialization.", errorJson.RootElement.GetProperty("Exception").GetString());
            Assert.Contains(nameof(InvalidOperationException), errorJson.RootElement.GetProperty("Exception").GetString());
            Assert.Contains("at ", errorJson.RootElement.GetProperty("Exception").GetString());
            Assert.Equal("persist", GetProperty(errorJson.RootElement, "Operation"));
            Assert.Equal("Test.Service", GetProperty(errorJson.RootElement, "Application"));

            foreach (var line in applicationLines.Concat(requestLines).Concat(errorLines))
            {
                using var document = JsonDocument.Parse(line);
                Assert.True(document.RootElement.TryGetProperty("Timestamp", out _));
                Assert.True(document.RootElement.TryGetProperty("Level", out _));
                Assert.True(document.RootElement.TryGetProperty("MessageTemplate", out _));
                Assert.True(document.RootElement.TryGetProperty("RenderedMessage", out _));
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void KeepsSameDayLegacyTextFilesUntouchedAndWritesJsonToSeparateDirectory()
    {
        var directory = CreateTemporaryDirectory();
        var date = DateTime.Today.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
        var legacyContents = new Dictionary<string, string>
        {
            [$"application-{date}.log"] = "legacy application text event",
            [$"requests-{date}.log"] = "legacy request text event",
            [$"errors-{date}.log"] = "legacy error text event"
        };

        try
        {
            foreach (var (fileName, contents) in legacyContents)
            {
                File.WriteAllText(Path.Combine(directory, fileName), contents);
            }

            using (var logger = CreateLogger(directory))
            {
                logger.ForContext("SourceContext", "Company.Service.Worker").Information("New application JSON event");
                logger.ForContext("SourceContext", RequestLoggingSourceContext).Information("New request JSON event");
                logger.ForContext("SourceContext", "Company.Service.Worker").Error("New error JSON event");
            }

            foreach (var (fileName, contents) in legacyContents)
            {
                Assert.Equal(contents, File.ReadAllText(Path.Combine(directory, fileName)));
            }

            var jsonDirectory = Path.Combine(directory, JsonDirectoryName);
            Assert.Single(ReadLogLines(directory, "application-*.log"));
            Assert.Single(ReadLogLines(directory, "requests-*.log"));
            Assert.Single(ReadLogLines(directory, "errors-*.log"));

            foreach (var line in ReadLogLines(directory, "*.log"))
            {
                using var document = JsonDocument.Parse(line);
                Assert.True(document.RootElement.TryGetProperty("RenderedMessage", out _));
            }

            Assert.Equal(3, Directory.GetFiles(jsonDirectory, "*.log").Length);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void PreservesRoutingForExceptionEventsBelowErrorLevel()
    {
        var directory = CreateTemporaryDirectory();

        try
        {
            using (var logger = CreateLogger(directory))
            {
                logger.ForContext("SourceContext", "Company.Service.Worker")
                    .Warning(new InvalidOperationException("Warning with exception"), "Recoverable failure");
            }

            Assert.Empty(ReadLogLines(directory, "application-*.log"));
            Assert.Empty(ReadLogLines(directory, "requests-*.log"));
            Assert.Single(ReadLogLines(directory, "errors-*.log"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void WritesTraceAndSpanIdentifiersAsJsonPropertiesWhenTracingIsEnabled()
    {
        var directory = CreateTemporaryDirectory();

        try
        {
            using var activity = new Activity("structured-log")
                .SetIdFormat(ActivityIdFormat.W3C)
                .Start();
            using (var logger = CreateLogger(directory, tracingEnabled: true))
            {
                logger.ForContext("SourceContext", "Company.Service.Traced")
                    .Information("Correlated event");
            }

            using var document = JsonDocument.Parse(Assert.Single(ReadLogLines(directory, "application-*.log")));
            Assert.Equal(activity.TraceId.ToHexString(), GetProperty(document.RootElement, "TraceId"));
            Assert.Equal(activity.SpanId.ToHexString(), GetProperty(document.RootElement, "SpanId"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void AppliesConfiguredRetentionLimitToExistingDailyFiles()
    {
        var defaults = new ServiceLoggingOptions();
        Assert.Equal("Logs", defaults.Directory);
        Assert.Equal(30, defaults.RetainedFileCountLimit);

        var directory = CreateTemporaryDirectory();
        try
        {
            const int retentionLimit = 7;
            var configured = new ServiceLoggingOptions
            {
                Directory = directory,
                RetainedFileCountLimit = retentionLimit
            };

            // Retention applies to JSON files in the dedicated directory, not legacy files in the base directory.
            var jsonDirectory = Path.Combine(directory, JsonDirectoryName);
            Directory.CreateDirectory(jsonDirectory);
            for (var daysAgo = 1; daysAgo <= 8; daysAgo++)
            {
                var date = DateTime.Today.AddDays(-daysAgo).ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
                File.WriteAllText(Path.Combine(jsonDirectory, $"application-{date}.log"), "{\"Message\":\"old event\"}");
            }

            using (var logger = new LoggerConfiguration()
                .ConfigureSerilog(
                    configured,
                    new ServiceIdentityOptions { Name = "Test.Service" },
                    new TestHostEnvironment { ContentRootPath = directory })
                .CreateLogger())
            {
                logger.Information("Rolling file verification");
            }

            var files = Directory.GetFiles(jsonDirectory, "application-*.log");
            Assert.Equal(retentionLimit, files.Length);

            var currentFile = Assert.Single(files.Where(path =>
                Path.GetFileName(path).Contains(DateTime.Today.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal)));
            Assert.EndsWith(".log", currentFile, StringComparison.Ordinal);
            Assert.DoesNotContain(files, path =>
                Path.GetFileName(path).Contains(DateTime.Today.AddDays(-8).ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static Serilog.Core.Logger CreateLogger(string directory, bool tracingEnabled = false) =>
        new LoggerConfiguration()
            .ConfigureSerilog(
                new ServiceLoggingOptions { Directory = directory, RetainedFileCountLimit = 7 },
                new ServiceIdentityOptions { Name = "Test.Service" },
                new TestHostEnvironment { ContentRootPath = directory },
                tracingEnabled)
            .CreateLogger();

    private static string[] ReadLogLines(string directory, string pattern) =>
        Directory.GetFiles(Path.Combine(directory, JsonDirectoryName), pattern)
            .SelectMany(File.ReadAllLines)
            .ToArray();

    private static string GetProperty(JsonElement root, string propertyName) =>
        root.GetProperty("Properties").GetProperty(propertyName).GetString()!;

    private static string CreateTemporaryDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"serilog-json-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "IntegrationTests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } =
            new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
