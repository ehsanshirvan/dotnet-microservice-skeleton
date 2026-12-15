namespace Company.Service.Api.Configuration;

public sealed class KeycloakOptions
{
    public const string SectionName = "Keycloak";

    public bool Enabled { get; set; }
    public string BaseUrl { get; set; } = string.Empty;
    public string Realm { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public bool RequireHttpsMetadata { get; set; } = true;
    public bool ValidateIssuer { get; set; } = true;
    public bool ValidateAudience { get; set; } = true;
    public bool ValidateLifetime { get; set; } = true;
    public string NameClaimType { get; set; } = "preferred_username";
    public string RoleClaimType { get; set; } = "roles";

    public string Authority =>
        $"{BaseUrl.TrimEnd('/')}/realms/{Uri.EscapeDataString(Realm)}";
}