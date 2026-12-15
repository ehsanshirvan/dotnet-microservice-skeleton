using System.Security.Claims;
using System.Text.Json;
using Company.Service.Api.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Company.Service.Api.Authentication;

/// <summary>Maps Keycloak realm roles and the configured API client's roles to ASP.NET Core role claims.</summary>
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
            var existing = identity.FindAll(_roleClaimType)
                .Select(static claim => claim.Value)
                .ToHashSet(StringComparer.Ordinal);

            foreach (var claim in identity.FindAll("realm_access").ToArray())
                AddRoles(claim.Value, identity, existing);

            if (!string.IsNullOrWhiteSpace(_clientId))
            {
                foreach (var claim in identity.FindAll("resource_access").ToArray())
                    AddClientRoles(claim.Value, identity, existing);
            }
        }

        return Task.FromResult(principal);
    }

    private void AddRoles(string json, ClaimsIdentity identity, HashSet<string> existing)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("roles", out var roles))
                AddRoleArray(roles, identity, existing);
        }
        catch (JsonException)
        {
            // Ignore malformed optional role claims; token signature and standard claims are validated separately.
        }
    }

    private void AddClientRoles(string json, ClaimsIdentity identity, HashSet<string> existing)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty(_clientId, out var client)
                || client.ValueKind != JsonValueKind.Object
                || !client.TryGetProperty("roles", out var roles))
                return;

            AddRoleArray(roles, identity, existing);
        }
        catch (JsonException)
        {
            // Ignore malformed optional role claims; token signature and standard claims are validated separately.
        }
    }

    private void AddRoleArray(JsonElement roles, ClaimsIdentity identity, HashSet<string> existing)
    {
        if (roles.ValueKind != JsonValueKind.Array)
            return;

        foreach (var role in roles.EnumerateArray())
        {
            if (role.ValueKind != JsonValueKind.String)
                continue;

            var value = role.GetString();
            if (!string.IsNullOrWhiteSpace(value) && existing.Add(value))
                identity.AddClaim(new Claim(_roleClaimType, value));
        }
    }
}
