using System.Security.Claims;
using System.Text.Json;
using Company.Service.Api.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Company.Service.Api.Authentication;

/// <summary>Maps Keycloak realm and client roles to the configured ASP.NET Core role claim.</summary>
public sealed class KeycloakClaimsTransformation : IClaimsTransformation
{
    private readonly string _roleClaimType;
    public KeycloakClaimsTransformation(IOptions<KeycloakOptions> options) => _roleClaimType = options.Value.RoleClaimType;

    public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal)
    {
        foreach (var identity in principal.Identities.Where(static identity => identity.IsAuthenticated))
        {
            var existing = identity.FindAll(_roleClaimType).Select(static claim => claim.Value).ToHashSet(StringComparer.Ordinal);
            foreach (var claim in identity.FindAll("realm_access")) AddRoles(claim.Value, identity, existing);
            foreach (var claim in identity.FindAll("resource_access")) AddClientRoles(claim.Value, identity, existing);
        }
        return Task.FromResult(principal);
    }

    private void AddRoles(string json, ClaimsIdentity identity, HashSet<string> existing)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.TryGetProperty("roles", out var roles)) AddRoleArray(roles, identity, existing);
    }

    private void AddClientRoles(string json, ClaimsIdentity identity, HashSet<string> existing)
    {
        using var document = JsonDocument.Parse(json);
        foreach (var client in document.RootElement.EnumerateObject())
            if (client.Value.TryGetProperty("roles", out var roles)) AddRoleArray(roles, identity, existing);
    }

    private void AddRoleArray(JsonElement roles, ClaimsIdentity identity, HashSet<string> existing)
    {
        if (roles.ValueKind != JsonValueKind.Array) return;
        foreach (var role in roles.EnumerateArray())
        {
            if (role.ValueKind != JsonValueKind.String) continue;
            var value = role.GetString();
            if (!string.IsNullOrWhiteSpace(value) && existing.Add(value)) identity.AddClaim(new Claim(_roleClaimType, value));
        }
    }
}
