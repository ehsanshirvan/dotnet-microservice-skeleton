using Company.Service.Api.Configuration;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    builder.Host.UseSerilog((context, _, loggerConfiguration) =>
        loggerConfiguration.ConfigureSerilog(
            context.Configuration,
            context.HostingEnvironment));

    var app = builder.Build();

    app.UseSerilogRequestLogging();

    app.Run();
    return 0;
}
catch (Exception exception)
{
    Log.Fatal(exception, "Application terminated unexpectedly.");
    return 1;
}
finally
{
    Log.CloseAndFlush();
}
