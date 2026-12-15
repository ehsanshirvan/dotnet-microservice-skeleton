# Keycloak authentication

The API can validate Keycloak-issued OAuth 2.0 / OpenID Connect access tokens using ASP.NET Core JWT bearer authentication. Authentication is opt-in so existing generated services and endpoints retain their current behavior until configured.

## Configuration

Set the following values in API configuration (environment variables are supported):

```json
{
  "Keycloak": {
    "Enabled": true,
    "Authority": "https://identity.example.com/realms/company",
    "Audience": "company-service",
    "RequireHttpsMetadata": true,
    "ValidateIssuer": true,
    "ValidateAudience": true,
    "ValidateLifetime": true,
    "NameClaimType": "preferred_username",
    "RoleClaimType": "roles"
  }
}
```

Authority is the realm issuer URL, not the Keycloak server root. Audience must match the audience claim emitted for this API; configure an audience mapper/client scope in Keycloak when necessary. Do not disable issuer, audience, lifetime, or HTTPS metadata validation in production.

Use environment variables or the approved configuration provider for environment-specific values. Do not commit client secrets or access tokens. This API validates bearer tokens; it does not implement a password grant, token endpoint, login UI, refresh-token storage, or Keycloak administration client.

## Authorization

Add [Authorize] to controllers/actions that require an authenticated user and [AllowAnonymous] to explicitly public actions. Use [Authorize(Roles = "orders.read")] or policy-based authorization for role checks. Keycloak realm roles and client roles in resource_access are projected to the configured RoleClaimType. Client roles from all clients are currently included, so use globally unique role names or introduce a client-specific mapping policy if stricter isolation is required.

No global fallback policy is applied; endpoint owners opt in explicitly.

## Claims and operations

Inbound claim mapping is disabled to preserve Keycloak claim names. The configured name claim defaults to preferred_username. Role transformation supports realm_access.roles and resource_access.<client>.roles access-token structures. The JWT bearer handler obtains discovery metadata and signing keys from the realm; token validation is local and does not call Keycloak for every request.

Configure the Keycloak client/audience mapper and token roles in the realm; the skeleton does not provision realms or clients. Ensure the API can reach the authority endpoint over TLS.
