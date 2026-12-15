using Microsoft.Extensions.Options;

namespace Company.Service.Api.Configuration;

public sealed class KeycloakOptionsValidator : IValidateOptions<KeycloakOptions>
{
    public ValidateOptionsResult Validate(string? name, KeycloakOptions options)
    {
        if (!options.Enabled) return ValidateOptionsResult.Success;
        var failures = new List<string>();
        if (!Uri.TryCreate(options.Authority, UriKind.Absolute, out var authority) || authority.Scheme is not ("http" or "https"))
            failures.Add("Keycloak:Authority must be an absolute HTTP(S) URL.");
        else if (options.RequireHttpsMetadata && authority.Scheme != Uri.UriSchemeHttps)
            failures.Add("Keycloak:Authority must use HTTPS when RequireHttpsMetadata is enabled.");
        if (string.IsNullOrWhiteSpace(options.Audience)) failures.Add("Keycloak:Audience is required when Keycloak is enabled.");
        if (string.IsNullOrWhiteSpace(options.NameClaimType)) failures.Add("Keycloak:NameClaimType cannot be empty.");
        if (string.IsNullOrWhiteSpace(options.RoleClaimType)) failures.Add("Keycloak:RoleClaimType cannot be empty.");
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
