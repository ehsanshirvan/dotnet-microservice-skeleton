# Keycloak authentication

The API validates Keycloak-issued OAuth 2.0 / OpenID Connect access tokens using ASP.NET Core JWT bearer authentication. Authentication is opt-in so existing generated services and endpoints retain their current behavior until configured.

## Configuration

Configure the Keycloak server root URL and realm separately. The API derives the OpenID Connect authority as {BaseUrl}/realms/{Realm}.

```json
{
  "Keycloak": {
    "Enabled": true,
    "BaseUrl": "https://identity.example.com",
    "Realm": "company",
    "Audience": "company-service",
    "ClientId": "company-service",
    "RequireHttpsMetadata": true,
    "ValidateIssuer": true,
    "ValidateAudience": true,
    "ValidateLifetime": true,
    "NameClaimType": "preferred_username",
    "RoleClaimType": "roles"
  }
}
```

For this example, the derived authority is https://identity.example.com/realms/company. If Keycloak is hosted under a reverse-proxy context path (for example https://identity.example.com/auth), include that path in BaseUrl; the derived authority will preserve it.

Environment variables are supported, for example:

- Keycloak__Enabled=true
- Keycloak__BaseUrl=https://identity.example.com
- Keycloak__Realm=company
- Keycloak__Audience=company-service
- Keycloak__ClientId=company-service

Audience must match the audience claim emitted for this API; configure an audience mapper/client scope in Keycloak when necessary. Do not disable issuer, audience, lifetime, or HTTPS metadata validation in production.

Do not commit client secrets or access tokens. This API validates bearer tokens; it does not implement a password grant, token endpoint, login UI, refresh-token storage, or Keycloak administration client.

## Authorization

Add [Authorize] to controllers/actions that require an authenticated user and [AllowAnonymous] to explicitly public actions. Use [Authorize(Roles = "orders.read")] or policy-based authorization for role checks. Keycloak realm roles are projected to the configured RoleClaimType. Client roles are mapped only from the client identified by ClientId; when ClientId is empty, client roles are not projected. This prevents roles belonging to unrelated clients from granting access to this API.

No global fallback policy is applied; endpoint owners opt in explicitly.

## Claims and operations

Inbound claim mapping is disabled to preserve Keycloak claim names. The configured name claim defaults to preferred_username. Role transformation supports realm_access.roles and resource_access.<client>.roles access-token structures. The JWT bearer handler obtains discovery metadata and signing keys from the derived realm authority. ASP.NET Core refreshes discovery/signing-key metadata when an unknown signing key is encountered; token validation is local and does not call Keycloak for every request.

Configure the Keycloak client/audience mapper and token roles in the realm; the skeleton does not provision realms or clients. Ensure the API can reach the authority endpoint over TLS.

## Application user context and reusable policies

The API registers `ICurrentUserService` as a scoped service. It exposes the current request's subject (`sub`), username (`preferred_username`), email, authenticated state, and distinct role values from the configured `RoleClaimType`. Outside an authenticated request, identity values are null and the role collection is empty.

Example injection:

```csharp
public sealed class OrdersController(ICurrentUserService currentUser) : ControllerBase
{
    [HttpGet("mine")]
    [Authorize]
    public IActionResult GetMine() => Ok(new { currentUser.UserId, currentUser.Username });
}
```

Register a named role policy in the composition root when the service needs it:

```csharp
builder.Services.AddKeycloakRolePolicy("OrdersRead", "orders.read");
```

Then apply `[Authorize(Policy = "OrdersRead")]` to the relevant controller or action. The extension requires an authenticated principal and the configured role claim; it does not create global fallback authorization rules.
