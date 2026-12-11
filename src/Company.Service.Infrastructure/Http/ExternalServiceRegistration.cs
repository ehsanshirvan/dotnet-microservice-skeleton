using Company.Service.Infrastructure.Configuration;
using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Hosting;

namespace Company.Service.Infrastructure.Http;

public static class ExternalServiceRegistration
{
    /// <summary>Registers outbound typed HTTP clients from the explicitly supplied assemblies.</summary>
    public static IServiceCollection AddExternalServices(
        this IServiceCollection services,
        IConfiguration configuration,
        params Assembly[] assemblies)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(assemblies);
        if (assemblies.Length == 0 || assemblies.Any(assembly => assembly is null))
            throw new ArgumentException("Supply at least one valid assembly to scan for external services.", nameof(assemblies));
        if (services.Any(descriptor => descriptor.ServiceType == typeof(ExternalHttpOptionsValidator)))
            throw new InvalidOperationException("External services may only be registered once.");

        var clients = assemblies.Distinct()
            .SelectMany(assembly => assembly.DefinedTypes)
            .Where(type => type.IsClass)
            .Select(type => (Type: type.AsType(), Attribute: type.GetCustomAttribute<ExternalServiceAttribute>(),
                Marked: typeof(IExternalService).IsAssignableFrom(type) && !type.IsAbstract))
            .Where(candidate => candidate.Marked || candidate.Attribute is not null)
            .OrderBy(candidate => candidate.Type.FullName, StringComparer.Ordinal)
            .Select(ValidateClient)
            .ToArray();

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var contracts = new HashSet<Type>();
        foreach (var client in clients)
        {
            if (!names.Add(client.Name))
                throw new InvalidOperationException($"Duplicate external service name '{client.Name}'.");
            if (!contracts.Add(client.Contract) || services.Any(d => d.ServiceType == client.Contract))
                throw new InvalidOperationException($"Duplicate external service contract '{client.Contract.FullName}'.");
        }

        services.AddSingleton(new ExternalHttpOptionsValidator(names));
        services.AddSingleton<IValidateOptions<ExternalHttpOptions>>(provider =>
            provider.GetRequiredService<ExternalHttpOptionsValidator>());
        services.AddOptions<ExternalHttpOptions>()
            .BindAtStartup(configuration.GetSection(ExternalHttpOptions.Section),
                binder => binder.ErrorOnUnknownConfiguration = true)
            .ValidateOnStart();

        if (clients.Length > 0)
            services.AddSingleton<IHostedService>(provider => new ValidateClientDependencies(provider, clients));

        foreach (var client in clients)
        {
            var builder = services.AddHttpClient(client.Name, (provider, http) =>
            {
                var policy = provider.GetRequiredService<IOptions<ExternalHttpOptions>>().Value;
                var options = policy.Clients[client.Name];
                var address = options.BaseUrl!;
                http.BaseAddress = new Uri(address.EndsWith('/') ? address : address + "/", UriKind.Absolute);
                http.Timeout = options.OptOut ? policy.Default.TotalTimeout!.Value : Timeout.InfiniteTimeSpan;
            });
            builder.AddExternalHttpResilience();
            BindTypedClient.MakeGenericMethod(client.Contract, client.Implementation).Invoke(null, [builder]);
        }

        return services;
    }

    private static readonly MethodInfo BindTypedClient = typeof(ExternalServiceRegistration)
        .GetMethod(nameof(AddTypedClient), BindingFlags.Static | BindingFlags.NonPublic)!;

    private static void AddTypedClient<TContract, TImplementation>(IHttpClientBuilder builder)
        where TContract : class
        where TImplementation : class, TContract
    {
        builder.AddTypedClient<TContract, TImplementation>();
    }

    private static Client ValidateClient((Type Type, ExternalServiceAttribute? Attribute, bool Marked) candidate)
    {
        var (type, attribute, marked) = candidate;
        var name = type.FullName;
        if (!marked)
            throw new InvalidOperationException($"External service '{name}' must be a concrete class implementing IExternalService.");
        if (attribute is null)
            throw new InvalidOperationException($"External service '{name}' is missing ExternalServiceAttribute.");
        if (attribute.ContractType is not { IsInterface: true, ContainsGenericParameters: false } contract
            || type.ContainsGenericParameters || !contract.IsAssignableFrom(type) || contract == typeof(IExternalService))
            throw new InvalidOperationException($"External service '{name}' must implement the specified closed interface contract.");
        if (string.IsNullOrWhiteSpace(attribute.ServiceName) || attribute.ServiceName.Any(
                character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '_')))
            throw new InvalidOperationException($"External service '{name}' needs a service name containing only ASCII letters, digits, '-' or '_'.");
        var constructors = type.GetConstructors();
        if (constructors.Length != 1 || constructors[0].GetParameters().Count(p => p.ParameterType == typeof(HttpClient)) != 1
            || constructors[0].GetParameters().Any(p => p.ParameterType.IsByRef || p.ParameterType.IsPointer || p.ParameterType.IsByRefLike))
            throw new InvalidOperationException($"External service '{name}' needs exactly one public constructor with one HttpClient parameter.");

        return new Client(attribute.ServiceName, contract, type, constructors[0]);
    }

    private sealed record Client(string Name, Type Contract, Type Implementation, ConstructorInfo Constructor);

    private sealed class ValidateClientDependencies(IServiceProvider provider, Client[] clients) : IHostedLifecycleService
    {
        public Task StartingAsync(CancellationToken cancellationToken)
        {
            var registrations = provider as IServiceProviderIsService
                ?? provider.GetService<IServiceProviderIsService>()
                ?? throw new InvalidOperationException("The DI container cannot inspect external service dependencies.");
            foreach (var client in clients)
            foreach (var parameter in client.Constructor.GetParameters())
            {
                if (parameter.ParameterType == typeof(HttpClient) || parameter.HasDefaultValue)
                    continue;

                var keyed = parameter.GetCustomAttribute<FromKeyedServicesAttribute>();
                var available = keyed is null
                    ? registrations.IsService(parameter.ParameterType)
                    : registrations is IServiceProviderIsKeyedService keyedServices
                        && keyedServices.IsKeyedService(parameter.ParameterType, keyed.Key);
                if (!available)
                    throw new InvalidOperationException($"External service '{client.Name}' ({client.Implementation.FullName}) "
                        + $"has no DI registration for constructor parameter '{parameter.Name}' ({parameter.ParameterType.FullName}).");
            }
            return Task.CompletedTask;
        }

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
