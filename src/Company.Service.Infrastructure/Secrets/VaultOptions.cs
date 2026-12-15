using Microsoft.Extensions.Configuration;

namespace Company.Service.Infrastructure.Secrets;

internal sealed class VaultOptions
{
    public const string SectionName = "Vault";

    public bool Enabled { get; init; }
    public string? Address { get; init; }
    public string? RoleId { get; init; }
    public string? SecretId { get; init; }
    public string MountPath { get; init; } = "secret";
    public string SecretPath { get; init; } = "application";
    public string KeyPrefix { get; init; } = "";
    public bool FailOnError { get; init; } = true;

    public static VaultOptions FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        return new VaultOptions
        {
            Enabled = section.GetValue<bool>(nameof(Enabled)),
            Address = section[nameof(Address)],
            RoleId = section[nameof(RoleId)],
            SecretId = section[nameof(SecretId)],
            MountPath = section[nameof(MountPath)] ?? "secret",
            SecretPath = section[nameof(SecretPath)] ?? "application",
            KeyPrefix = section[nameof(KeyPrefix)] ?? "",
            FailOnError = section.GetValue(nameof(FailOnError), true)
        };
    }

    public void Validate()
    {
        if (!Enabled) return;

        if (!Uri.TryCreate(Address, UriKind.Absolute, out var address)
            || (address.Scheme != Uri.UriSchemeHttps && address.Scheme != Uri.UriSchemeHttp)
            || !string.IsNullOrEmpty(address.UserInfo))
            throw new InvalidOperationException("Vault:Address must be an absolute HTTP(S) URL without embedded credentials.");

        var isLoopbackHost = string.Equals(address.Host, "localhost", StringComparison.OrdinalIgnoreCase)
            || (System.Net.IPAddress.TryParse(address.Host, out var ipAddress)
                && System.Net.IPAddress.IsLoopback(ipAddress));
        if (address.Scheme != Uri.UriSchemeHttps && !isLoopbackHost)
            throw new InvalidOperationException("Vault must use HTTPS except for a local development endpoint.");

        if (string.IsNullOrWhiteSpace(RoleId) || string.IsNullOrWhiteSpace(SecretId))
            throw new InvalidOperationException("Vault:RoleId and Vault:SecretId must be supplied by the deployment environment.");

        if (string.IsNullOrWhiteSpace(MountPath) || string.IsNullOrWhiteSpace(SecretPath)
            || MountPath.StartsWith('/') || SecretPath.StartsWith('/')
            || MountPath.Contains("..", StringComparison.Ordinal) || SecretPath.Contains("..", StringComparison.Ordinal))
            throw new InvalidOperationException("Vault:MountPath and Vault:SecretPath must be relative Vault paths.");
    }
}