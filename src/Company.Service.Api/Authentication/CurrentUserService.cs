using System.Security.Claims;
using Company.Service.Api.Configuration;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace Company.Service.Api.Authentication;

public sealed class CurrentUserService : ICurrentUserService
{
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly string _roleClaimType;

    public CurrentUserService(
        IHttpContextAccessor httpContextAccessor,
        IOptions<KeycloakOptions> options)
    {
        _httpContextAccessor = httpContextAccessor;
        _roleClaimType = options.Value.RoleClaimType;
    }

    private ClaimsPrincipal? Principal => _httpContextAccessor.HttpContext?.User;

    public string? UserId => Principal?.FindFirstValue("sub");
    public string? Username => Principal?.FindFirstValue("preferred_username");
    public string? Email => Principal?.FindFirstValue("email");
    public bool IsAuthenticated => Principal?.Identity?.IsAuthenticated == true;

    public IReadOnlyCollection<string> Roles => Principal?.FindAll(_roleClaimType)
        .Select(static claim => claim.Value)
        .Distinct(StringComparer.Ordinal)
        .ToArray() ?? [];

    public bool HasRole(string role) =>
        !string.IsNullOrWhiteSpace(role) && Roles.Contains(role, StringComparer.Ordinal);
}
