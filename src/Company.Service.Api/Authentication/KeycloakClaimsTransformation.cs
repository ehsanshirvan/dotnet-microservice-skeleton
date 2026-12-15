using System.Security.Claims;
using System.Text.Json;
using Company.Service.Api.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Company.Service.Api.Authentication;

/// <summary>Maps only the configured API client's Keycloak roles to ASP.NET Core role claims.</summary>
public sealed class KeycloakClaimsTransformation : IClaimsTransformation
{
    private readonly string _roleClaimType;
    private readonly string _clientId;

    public KeycloakClaimsTransformation(IOptions<KeycloakOptions> options)
    {
        _roleClaimType = options.Value.RoleClaimType;
        _clientId = options.Value.ClientId;
    }

    public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        foreach (var identity in principal.Identities.Where(static identity => identity.IsAuthenticated))
        {
            // Never trust a generic role claim (or one projected by another authentication source).
            // Rebuild the API role set exclusively from this API client's resource_access entry.
            foreach (var claim in identity.FindAll(_roleClaimType).ToArray())
                identity.RemoveClaim(claim);

            if (string.IsNullOrWhiteSpace(_clientId))
                continue;

            var mappedRoles = new HashSet<string>(StringComparer.Ordinal);
            foreach (var claim in identity.FindAll("resource_access").ToArray())
                AddClientRoles(claim.Value, identity, mappedRoles);
        }

        return Task.FromResult(principal);
    }

    private void AddClientRoles(string json, ClaimsIdentity identity, HashSet<string> mappedRoles)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty(_clientId, out var client)
                || client.ValueKind != JsonValueKind.Object
                || !client.TryGetProperty("roles", out var roles)
                || roles.ValueKind != JsonValueKind.Array)
                return;

            foreach (var role in roles.EnumerateArray())
            {
                if (role.ValueKind != JsonValueKind.String)
                    continue;

                var value = role.GetString();
                if (!string.IsNullOrWhiteSpace(value) && mappedRoles.Add(value))
                    identity.AddClaim(new Claim(_roleClaimType, value));
            }
        }
        catch (JsonException)
        {
            // Ignore malformed optional role claims; token signature and standard claims are validated separately.
        }
    }
}
