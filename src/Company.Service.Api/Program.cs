using Autofac.Extensions.DependencyInjection;
using Company.Service.Api.Authentication;
using Company.Service.Api.Configuration;
using Company.Service.Infrastructure.Caching;
using Company.Service.Infrastructure.Http;
using Company.Service.Infrastructure.Secrets;
using Microsoft.Extensions.Options;
using FluentValidation;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);
    builder.Configuration.AddHashiCorpVault();
    builder.Host.UseServiceProviderFactory(new AutofacServiceProviderFactory());

    builder.Services.AddServiceLoggingOptions(builder.Configuration, builder.Environment);
    var openTelemetryEnabled = builder.Services.AddOpenTelemetryOptions(builder.Configuration);
    if (openTelemetryEnabled)
    {
        builder.Services.AddServiceOpenTelemetry();
    }
    builder.Host.UseSerilog((context, services, loggerConfiguration) =>
        loggerConfiguration.ConfigureSerilog(
            services.GetRequiredService<IOptions<ServiceLoggingOptions>>().Value,
            services.GetRequiredService<IOptions<ServiceIdentityOptions>>().Value,
            context.HostingEnvironment,
            services.GetRequiredService<IOptions<OpenTelemetryOptions>>().Value.Enabled));

    builder.Services.AddExternalServices(builder.Configuration, typeof(ExternalServiceAttribute).Assembly);
    builder.Services.AddServiceRedisCache(builder.Configuration);
    builder.Services.AddServiceIdempotency(builder.Configuration);
    builder.Services.AddHealthChecks();
    builder.Services.AddServiceRateLimiting(builder.Configuration);
    builder.Services.AddKeycloakOptions(builder.Configuration);
    builder.Services.AddKeycloakAuthentication();
    builder.Services.AddAutoMapper(static _ => { }, typeof(Program).Assembly);
    builder.Services.AddValidatorsFromAssemblyContaining<Program>();
#if ENABLE_CQRS
    builder.Services.AddMediatR(options =>
        options.RegisterServicesFromAssembly(typeof(Company.Service.Application.CqrsHandlerAssembly).Assembly));
#endif
    builder.Services.AddControllers().AddNewtonsoftJson();
    builder.Services.AddServiceApiVersioning();
    if (builder.Environment.IsDevelopment())
    {
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen();
        builder.Services.AddSwaggerGenNewtonsoftSupport();
        builder.Services.ConfigureOptions<VersionedSwaggerOptions>();
    }

    var app = builder.Build();

    app.UseSerilogRequestLogging();
    app.UseRouting();
    app.UseAuthentication();
    app.UseMiddleware<IdempotencyKeyScopeMiddleware>();
    app.UseRateLimiter();
    app.UseAuthorization();
    app.MapServiceHealthChecks();
    app.MapControllers();

    if (app.Environment.IsDevelopment())
        app.MapServiceSwagger();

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
