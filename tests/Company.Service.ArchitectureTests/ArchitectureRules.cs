using System.Reflection;
using System.Runtime.CompilerServices;
using Architecture = ArchUnitNET.Domain.Architecture;
using Assembly = System.Reflection.Assembly;
using Type = System.Type;
using ArchUnitNET.Loader;
using ArchUnitNET.xUnit;
using Company.Service.Infrastructure.Http;
using Microsoft.AspNetCore.Mvc;
using Mono.Cecil;
using Xunit;
using static ArchUnitNET.Fluent.ArchRuleDefinition;

namespace Company.Service.ArchitectureTests;

public sealed class ArchitectureRules
{
    private static readonly Assembly Domain = Assembly.Load("Company.Service.Domain");
    private static readonly Assembly Application = Assembly.Load("Company.Service.Application");
    private static readonly Assembly Infrastructure = typeof(ExternalServiceAttribute).Assembly;
    private static readonly Assembly Api = Assembly.Load("Company.Service.Api");

    private static readonly Assembly[] Layers = [Domain, Application, Infrastructure, Api];

    private static readonly Architecture Architecture = new ArchLoader()
        .LoadAssemblies([.. Layers, typeof(ControllerBase).Assembly]).Build();

    [Fact]
    public void CompiledBusinessCodeDoesNotDependOutward()
    {
        Types().That().ResideInAssembly(Domain).Should().NotDependOnAny(
            Types().That().ResideInAssembly(Application, Infrastructure, Api)).WithoutRequiringPositiveResults().Check(Architecture);
        Types().That().ResideInAssembly(Application).Should().NotDependOnAny(
            Types().That().ResideInAssembly(Infrastructure, Api)).WithoutRequiringPositiveResults().Check(Architecture);
        Types().That().ResideInAssembly(Infrastructure).Should().NotDependOnAny(
            Types().That().ResideInAssembly(Api)).WithoutRequiringPositiveResults().Check(Architecture);

        foreach (var assembly in new[] { Domain, Application })
        {
            var disallowed = assembly.GetReferencedAssemblies().Where(reference =>
                reference.Name!.StartsWith("Polly", StringComparison.Ordinal)
                || reference.Name.StartsWith("Microsoft.Extensions.Http.Resilience", StringComparison.Ordinal)
                || reference.Name.StartsWith("Microsoft.Extensions.Configuration", StringComparison.Ordinal)
                || reference.Name.StartsWith("Microsoft.Extensions.Options", StringComparison.Ordinal));
            Assert.Empty(disallowed);
        }
    }

    [Fact]
    public void ControllersDependOnContractsInsteadOfExternalImplementations()
    {
        Classes().That().AreAssignableTo(typeof(ControllerBase)).Should().NotDependOnAny(
            Classes().That().AreAssignableTo(typeof(IExternalService))).WithoutRequiringPositiveResults().Check(Architecture);
    }

    [Fact]
    public void ExternalAdaptersCarryBothDiscoveryMarkers()
    {
        foreach (var type in OwnTypes().Where(type => type.IsClass && !type.IsAbstract
                     && !type.IsDefined(typeof(CompilerGeneratedAttribute))))
        {
            var marker = typeof(IExternalService).IsAssignableFrom(type);
            var attribute = type.GetCustomAttribute<ExternalServiceAttribute>();
            var acceptsHttpClient = type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .SelectMany(c => c.GetParameters()).Any(p => p.ParameterType == typeof(HttpClient));
            if (!marker && attribute is null && !acceptsHttpClient)
                continue;

            Assert.True(marker && attribute is not null,
                $"{type.FullName} must implement IExternalService and apply ExternalServiceAttribute.");
            Assert.Equal(Infrastructure, type.Assembly);
        }
    }

    [Fact]
    public void ApplicationOwnedBaseClassesStartWithBase()
    {
        var owned = Layers.ToHashSet();
        foreach (var parent in OwnTypes().Select(type => type.BaseType).OfType<Type>()
                     .Where(parent => owned.Contains(parent.Assembly)
                         && !parent.IsDefined(typeof(CompilerGeneratedAttribute))).Distinct())
            Assert.StartsWith("Base", parent.Name, StringComparison.Ordinal);
    }

    [Fact]
    public void OnlyTheRegistrarMayCreateOrRegisterHttpClientsAndResilience()
    {
        ExamineMethods((type, _, called) =>
        {
            var member = called.DeclaringType.FullName;
            if (member == "System.Net.Http.HttpClient" && called.Name == ".ctor")
                return IsOwnedBy(type, "Company.Service.Infrastructure.Secrets.VaultBootstrapHttpClientFactory")
                    ? null : "constructs an HttpClient directly";
            if ((member == "System.Net.Http.IHttpClientFactory" && called.Name == "CreateClient")
                || (called.DeclaringType.Namespace == "Microsoft.Extensions.DependencyInjection"
                    && called.Name is "AddHttpClient" or "AddTypedClient" or "ConfigureHttpClientDefaults"))
                return IsOwnedBy(type, typeof(ExternalServiceRegistration).FullName!)
                    ? null : "registers or creates a client outside ExternalServiceRegistration";
            if (called.DeclaringType.Namespace == "Microsoft.Extensions.DependencyInjection"
                && called.Name is "AddResilienceHandler" or "AddStandardResilienceHandler"
                    or "AddStandardHedgingHandler" or "AddPolicyHandler" or "AddTransientHttpErrorPolicy")
                return IsOwnedBy(type, "Company.Service.Infrastructure.Http.HttpResilienceRegistration")
                    ? null : "adds a resilience handler outside HttpResilienceRegistration";
            return null;
        });
    }

    [Fact]
    public void ConfigurationReadsAreConfinedToTypedOptionsRegistration()
    {
        string[] allowed =
        [
            typeof(ExternalServiceRegistration).FullName!,
            "Company.Service.Infrastructure.Configuration.StartupOptionsBinding",
            "Company.Service.Infrastructure.Caching.RedisCacheRegistration",
            "Company.Service.Api.Configuration.ServiceLoggingOptionsRegistration",
            "Company.Service.Api.Configuration.RateLimitingConfiguration",
            "Company.Service.Api.Configuration.KeycloakOptionsRegistration",
            "Company.Service.Api.Configuration.OpenTelemetryOptionsRegistration",
            "Company.Service.Api.Configuration.OpenTelemetryRegistration",
            "Company.Service.Infrastructure.Secrets.VaultBootstrapConfiguration"
        ];
        ExamineMethods((type, _, called) =>
        {
            if (!IsConfigurationType(called.DeclaringType))
                return null;

            if (IsAllowedVaultConfigurationProviderCall(type, called))
                return null;

            return allowed.Any(name => IsOwnedBy(type, name)) ? null : "reads configuration outside the options binders";
        });

        foreach (var layer in Layers)
        {
            using var module = ModuleDefinition.ReadModule(layer.Location);
            foreach (var type in module.GetTypes().Where(type => !allowed.Append("Program").Any(name => IsOwnedBy(type, name))))
            {
                var signatures = type.Interfaces.Select(implementation => implementation.InterfaceType)
                    .Concat(type.Fields.Select(field => field.FieldType))
                    .Concat(type.Methods.Select(method => method.ReturnType))
                    .Concat(type.Methods.SelectMany(method => method.Parameters.Select(parameter => parameter.ParameterType)));
                var violation = signatures.FirstOrDefault(IsConfigurationType);
                Assert.True(violation is null, $"{type.FullName} consumes raw configuration: {violation?.FullName}");
            }
        }
    }

    [Fact]
    public void KnownSingletonRegistrationsDoNotConsumeScopedOptions()
    {
        ExamineMethods((_, _, called) =>
        {
            if (called is not GenericInstanceMethod generic || called.Name != "AddSingleton"
                || called.DeclaringType.Namespace != "Microsoft.Extensions.DependencyInjection")
                return null;
            var implementation = generic.GenericArguments[^1];
            if (!Layers.Any(layer => layer.GetName().Name == implementation.Scope.Name))
                return null;

            return implementation.Resolve().Methods.Where(method => method.IsConstructor)
                .SelectMany(method => method.Parameters)
                .Any(parameter => parameter.ParameterType.GetElementType().FullName == "Microsoft.Extensions.Options.IOptionsSnapshot`1")
                ? "registers a singleton with a scoped IOptionsSnapshot dependency" : null;
        });
    }

    internal static bool IsAllowedVaultConfigurationProviderCall(TypeDefinition owner, MethodReference called) =>
        owner.FullName == "Company.Service.Infrastructure.Secrets.VaultConfigurationProvider"
        && called.DeclaringType.GetElementType().FullName == "Microsoft.Extensions.Configuration.ConfigurationProvider"
        && called.Name is ".ctor" or "set_Data";

    private static bool IsConfigurationType(TypeReference type)
    {
        var elementType = type.GetElementType();
        return elementType.Namespace == "Microsoft.Extensions.Configuration"
            || type is GenericInstanceType instance && instance.GenericArguments.Any(IsConfigurationType);
    }

    [Fact]
    public void ConfigurationProviderExceptionsAreLimitedToVaultProviderConstructorAndDataSetter()
    {
        using var module = ModuleDefinition.CreateModule("ArchitectureRuleFixture", ModuleKind.Dll);
        var configurationProvider = new TypeReference(
            "Microsoft.Extensions.Configuration", "ConfigurationProvider", module, module.TypeSystem.CoreLibrary);
        var vaultProvider = new TypeDefinition(
            "Company.Service.Infrastructure.Secrets", "VaultConfigurationProvider",
            Mono.Cecil.TypeAttributes.Class, configurationProvider);
        var unrelatedProvider = new TypeDefinition(
            "Company.Service.Infrastructure.Secrets", "UnrelatedConfigurationProvider",
            Mono.Cecil.TypeAttributes.Class, configurationProvider);
        var constructor = new MethodReference(".ctor", module.TypeSystem.Void, configurationProvider);
        var dataSetter = new MethodReference("set_Data", module.TypeSystem.Void, configurationProvider);
        var load = new MethodReference("Load", module.TypeSystem.Void, configurationProvider);

        Assert.True(IsAllowedVaultConfigurationProviderCall(vaultProvider, constructor));
        Assert.True(IsAllowedVaultConfigurationProviderCall(vaultProvider, dataSetter));
        Assert.False(IsAllowedVaultConfigurationProviderCall(unrelatedProvider, constructor));
        Assert.False(IsAllowedVaultConfigurationProviderCall(unrelatedProvider, dataSetter));
        Assert.False(IsAllowedVaultConfigurationProviderCall(vaultProvider, load));
    }

    private static IEnumerable<Type> OwnTypes() => Layers.SelectMany(layer => layer.GetTypes());

    private static bool IsOwnedBy(TypeDefinition type, string fullName) =>
        type.FullName == fullName || (type.DeclaringType is { } owner && IsOwnedBy(owner, fullName));

    private static void ExamineMethods(Func<TypeDefinition, MethodDefinition, MethodReference, string?> check)
    {
        foreach (var layer in Layers)
        {
            using var module = ModuleDefinition.ReadModule(layer.Location);
            foreach (var type in module.GetTypes())
            foreach (var method in type.Methods.Where(method => method.HasBody))
            foreach (var instruction in method.Body.Instructions)
            {
                if (instruction.Operand is not MethodReference called)
                    continue;
                var error = check(type, method, called);
                Assert.True(error is null, $"{method.FullName} {error}: {called.FullName}");
            }
        }
    }
}
