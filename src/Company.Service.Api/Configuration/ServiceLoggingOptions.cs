using Company.Service.Infrastructure.Configuration;
using System.ComponentModel.DataAnnotations;
using Serilog.Events;

namespace Company.Service.Api.Configuration;

internal sealed class ServiceLoggingOptions
{
    [EnumDataType(typeof(LogEventLevel))]
    public LogEventLevel MinimumLevel { get; set; }
    [Required]
    public string Directory { get; set; } = "Logs";
    [Range(1, int.MaxValue)]
    public int RetainedFileCountLimit { get; set; } = 30;
}

internal sealed class ServiceIdentityOptions
{
    [Required]
    public string Name { get; set; } = "Company.Service.Api";
}

internal static class ServiceLoggingOptionsRegistration
{
    internal static void AddServiceLoggingOptions(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        services.AddOptions<ServiceLoggingOptions>()
            .Configure(options => options.MinimumLevel =
                environment.IsDevelopment() ? LogEventLevel.Debug : LogEventLevel.Information)
            .BindAtStartup(configuration.GetSection("Logging"))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddOptions<ServiceIdentityOptions>()
            .BindAtStartup(configuration.GetSection("Application"))
            .ValidateDataAnnotations()
            .ValidateOnStart();
    }
}
