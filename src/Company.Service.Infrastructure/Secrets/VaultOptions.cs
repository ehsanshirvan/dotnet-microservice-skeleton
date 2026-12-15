namespace Company.Service.Infrastructure.Secrets;

internal sealed class VaultOptions
{
    public const string SectionName = "Vault";

    public bool Enabled { get; set; }
    public string? Address { get; set; }
    public string? RoleId { get; set; }
    public string? SecretId { get; set; }
    public string MountPath { get; set; } = "secret";
    public string SecretPath { get; set; } = "application";
    public string KeyPrefix { get; set; } = "";
    public bool FailOnError { get; set; } = true;

    public void Validate()
    {
        if (!Enabled) return;

        if (!Uri.TryCreate(Address, UriKind.Absolute, out var address)
            || (address.Scheme != Uri.UriSchemeHttps && address.Scheme != Uri.UriSchemeHttp)
            || !string.IsNullOrEmpty(address.UserInfo)
            || !string.IsNullOrEmpty(address.Query)
            || !string.IsNullOrEmpty(address.Fragment))
            throw new InvalidOperationException("Vault:Address must be an absolute HTTP(S) URL without embedded credentials, query, or fragment.");

        var isLoopbackHost = string.Equals(address.Host, "localhost", StringComparison.OrdinalIgnoreCase)
            || (System.Net.IPAddress.TryParse(address.Host, out var ipAddress)
                && System.Net.IPAddress.IsLoopback(ipAddress));
        if (address.Scheme != Uri.UriSchemeHttps && !isLoopbackHost)
            throw new InvalidOperationException("Vault must use HTTPS except for a local development endpoint.");

        if (string.IsNullOrWhiteSpace(RoleId) || string.IsNullOrWhiteSpace(SecretId))
            throw new InvalidOperationException("Vault:RoleId and Vault:SecretId must be supplied by the deployment environment.");

        if (!IsRelativeVaultPath(MountPath) || !IsRelativeVaultPath(SecretPath))
            throw new InvalidOperationException("Vault:MountPath and Vault:SecretPath must be non-empty relative Vault paths.");
    }

    private static bool IsRelativeVaultPath(string path) =>
        !string.IsNullOrWhiteSpace(path)
        && !path.StartsWith("/", StringComparison.Ordinal)
        && !path.Contains("..", StringComparison.Ordinal)
        && !path.Contains('\\');
}
