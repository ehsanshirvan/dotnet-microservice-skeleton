using System.Reflection;
using System.Reflection.Emit;
using Company.Service.Api.Configuration;
using Autofac.Extensions.DependencyInjection;
using Company.Service.Infrastructure.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

public sealed class ConfigurationValidationTests
{
    [Theory]
    [InlineData(true, false, true, true, "missing ExternalServiceAttribute")]
    [InlineData(false, true, true, true, "implementing IExternalService")]
    [InlineData(true, true, false, true, "closed interface contract")]
    [InlineData(true, true, true, false, "one public constructor with one HttpClient")]
    public void DiscoveryRejectsMalformedAdapters(
        bool marker, bool attribute, bool contract, bool constructor, string error)
    {
        var module = NewModule();
        AddAdapter(module, "Adapter", typeof(IContract), "probe", marker, attribute, contract, constructor);
        var exception = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddExternalServices(new ConfigurationBuilder().Build(), module.Assembly));

        Assert.Contains("Adapter", exception.Message);
        Assert.Contains(error, exception.Message);
    }

    [Theory]
    [InlineData(true, "Duplicate external service name")]
    [InlineData(false, "Duplicate external service contract")]
    public void DiscoveryRejectsDuplicates(bool duplicateName, string error)
    {
        var module = NewModule();
        AddAdapter(module, "AdapterA", typeof(IContract), "probe");
        AddAdapter(module, "AdapterB", duplicateName ? typeof(IAnotherContract) : typeof(IContract),
            duplicateName ? "PROBE" : "another");
        var exception = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddExternalServices(new ConfigurationBuilder().Build(), module.Assembly));

        Assert.Contains(error, exception.Message);
    }

    [Fact]
    public void RejectsRunningRegistrationTwice()
    {
        var services = new ServiceCollection();
        var configuration = new ConfigurationBuilder().Build();
        services.AddExternalServices(configuration, typeof(ExternalServiceAttribute).Assembly);
        var exception = Assert.Throws<InvalidOperationException>(() =>
            services.AddExternalServices(configuration, typeof(ExternalServiceAttribute).Assembly));

        Assert.Contains("registered once", exception.Message);
    }

    [Fact]
    public async Task DiscoveryDoesNotScanOtherLoadedAssemblies()
    {
        var unlisted = NewModule();
        AddAdapter(unlisted, "Unlisted", typeof(IContract), "unlisted");
        var builder = Host.CreateApplicationBuilder();
        HttpResilienceTests.AddBaseline(builder.Configuration);
        builder.Services.AddExternalServices(builder.Configuration, typeof(ExternalServiceAttribute).Assembly);
        using var host = builder.Build();
        await host.StartAsync();

        Assert.Null(host.Services.GetService<IContract>());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ConstructorDependenciesAreInspectedWithoutActivatingTheAdapter(bool autofac, bool registered)
    {
        var module = NewModule();
        AddAdapter(module, "AdapterWithDependency", typeof(IContract), "probe", dependency: typeof(IDependency));
        var builder = Host.CreateApplicationBuilder();
        HttpResilienceTests.AddBaseline(builder.Configuration);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ExternalHttp:Clients:probe:BaseUrl"] = "https://example.invalid/"
        });
        if (autofac)
            builder.ConfigureContainer(new AutofacServiceProviderFactory());
        if (registered)
            builder.Services.AddTransient<IDependency>(_ => throw new InvalidOperationException("Must not be activated at startup."));
        builder.Services.AddExternalServices(builder.Configuration, module.Assembly);
        using var host = builder.Build();

        if (registered)
            await host.StartAsync();
        else
        {
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());
            Assert.Contains("External service 'probe'", exception.Message);
            Assert.Contains(nameof(IDependency), exception.Message);
        }
    }

    [Fact]
    public async Task MissingDefaultSettingsFailAtStartup()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            DisableDefaults = true
        });
        builder.Services.AddExternalServices(builder.Configuration, typeof(ExternalServiceAttribute).Assembly);
        using var host = builder.Build();

        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
        Assert.Contains("ExternalHttp:Default:MaxRetryAttempts", exception.Message);
        Assert.Contains("ExternalHttp:Default:PermitLimit", exception.Message);
    }

    [Theory]
    [InlineData(null, null, "Missing configuration 'ExternalHttp:Clients:probe'")]
    [InlineData("ExternalHttp:Clients:probe:OptOut", "true", "ExternalHttp:Clients:probe:BaseUrl")]
    [InlineData("ExternalHttp:Clients:probe:BaseUrl", "/relative/path", "BaseUrl")]
    [InlineData("ExternalHttp:Clients:probe:BaseUrl", "https://user:DO-NOT-LOG@example.invalid/", "BaseUrl")]
    [InlineData("ExternalHttp:Clients:probe:Resilience:AttemptTimeout", "00:00:31", "AttemptTimeout")]
    [InlineData("ExternalHttp:Clients:probe:Resilience:MinimumThroughput", "1", "MinimumThroughput")]
    [InlineData("ExternalHttp:Clients:probe:Resilience:SamplingDuration", "00:00:00.100", "SamplingDuration")]
    [InlineData("ExternalHttp:Default:PermitLimit", "0", "PermitLimit")]
    public async Task InvalidExternalConfigurationFailsAtHostStart(string? key, string? value, string error)
    {
        var module = NewModule();
        AddAdapter(module, "Adapter", typeof(IContract), "probe");
        var builder = Host.CreateApplicationBuilder();
        HttpResilienceTests.AddBaseline(builder.Configuration);
        if (key is not null)
        {
            var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            if (!key.EndsWith("BaseUrl", StringComparison.Ordinal) && !key.EndsWith("OptOut", StringComparison.Ordinal))
                values["ExternalHttp:Clients:probe:BaseUrl"] = "https://example.invalid/";
            values[key] = value;
            builder.Configuration.AddInMemoryCollection(values);
        }
        builder.Services.AddExternalServices(builder.Configuration, module.Assembly);
        using var host = builder.Build();
        var exception = await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());

        Assert.Contains(error, exception.Message);
        Assert.DoesNotContain("DO-NOT-LOG", exception.ToString());
    }

    [Fact]
    public async Task MalformedOptionReportsItsKeyWithoutLeakingTheValue()
    {
        const string key = "ExternalHttp:Default:MaxRetryAttempts";
        var builder = Host.CreateApplicationBuilder();
        HttpResilienceTests.AddBaseline(builder.Configuration);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { [key] = "DO-NOT-LOG" });
        builder.Services.AddExternalServices(builder.Configuration, typeof(ExternalServiceAttribute).Assembly);
        using var host = builder.Build();
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync());

        Assert.Contains(key, exception.Message);
        Assert.DoesNotContain("DO-NOT-LOG", exception.ToString());
    }

    [Theory]
    [InlineData("Logging:RetainedFileCountLimit", "0", "RetainedFileCountLimit")]
    [InlineData("Logging:MinimumLevel", "everything", "MinimumLevel")]
    [InlineData("Application:Name", "", "Name")]
    public async Task InvalidLoggingConfigurationFailsAtHostStart(string key, string value, string member)
    {
        var builder = Host.CreateApplicationBuilder();
        HttpResilienceTests.AddBaseline(builder.Configuration);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { [key] = value });
        builder.Services.AddServiceLoggingOptions(builder.Configuration, builder.Environment);
        using var host = builder.Build();
        var exception = await Record.ExceptionAsync(() => host.StartAsync());

        Assert.NotNull(exception);
        Assert.Contains(member, exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    public interface IContract;
    public interface IAnotherContract;
    public interface IDependency;

    private static ModuleBuilder NewModule() =>
        AssemblyBuilder.DefineDynamicAssembly(new AssemblyName($"Fixtures.{Guid.NewGuid():N}"),
            AssemblyBuilderAccess.RunAndCollect).DefineDynamicModule("fixtures");

    private static void AddAdapter(ModuleBuilder module, string name, Type contract, string serviceName,
        bool marker = true, bool attribute = true, bool implementsContract = true, bool acceptsHttp = true,
        Type? dependency = null)
    {
        var type = module.DefineType(name, TypeAttributes.Public | TypeAttributes.Class);
        if (marker)
            type.AddInterfaceImplementation(typeof(IExternalService));
        if (implementsContract)
            type.AddInterfaceImplementation(contract);
        if (attribute)
            type.SetCustomAttribute(new CustomAttributeBuilder(
                typeof(ExternalServiceAttribute).GetConstructor([typeof(Type), typeof(string)])!, [contract, serviceName]));
        Type[] parameters = (acceptsHttp, dependency) switch
        {
            (true, null) => [typeof(HttpClient)],
            (true, not null) => [typeof(HttpClient), dependency],
            _ => []
        };
        var constructor = type.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, parameters);
        if (dependency is not null)
            constructor.DefineParameter(2, ParameterAttributes.None, "dependency");
        var il = constructor.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, typeof(object).GetConstructor(Type.EmptyTypes)!);
        il.Emit(OpCodes.Ret);
        type.CreateType();
    }
}
