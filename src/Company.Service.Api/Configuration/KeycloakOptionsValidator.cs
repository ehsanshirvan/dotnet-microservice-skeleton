using Microsoft.Extensions.Options;

namespace Company.Service.Api.Configuration;

public sealed class KeycloakOptionsValidator : IValidateOptions<KeycloakOptions>
{
    public ValidateOptionsResult Validate(string? name, KeycloakOptions options)
    {
        if (!options.Enabled) return ValidateOptionsResult.Success;

        var failures = new List<string>();

        if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var baseUrl) ||
            baseUrl.Scheme != Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(baseUrl.Query) ||
            !string.IsNullOrEmpty(baseUrl.Fragment))
        {
            failures.Add("Keycloak:BaseUrl must be an absolute HTTPS URL without a query string or fragment.");
        }

        if (string.IsNullOrWhiteSpace(options.Realm))
            failures.Add("Keycloak:Realm is required when Keycloak is enabled.");

        if (string.IsNullOrWhiteSpace(options.Audience))
            failures.Add("Keycloak:Audience is required when Keycloak is enabled.");

        if (string.IsNullOrWhiteSpace(options.NameClaimType))
            failures.Add("Keycloak:NameClaimType cannot be empty.");

        if (string.IsNullOrWhiteSpace(options.RoleClaimType))
            failures.Add("Keycloak:RoleClaimType cannot be empty.");

        return failures.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(failures);
    }
}
