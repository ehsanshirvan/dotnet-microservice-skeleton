namespace Company.Service.Infrastructure.Http;

/// <summary>Marks an outbound typed client whose contract can be injected by consumers.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ExternalServiceAttribute(Type contractType, string serviceName) : Attribute
{
    public Type ContractType { get; } = contractType;
    public string ServiceName { get; } = serviceName;
}

/// <summary>Identifies an implementation that must use the external service registrar.</summary>
public interface IExternalService;
