using Microsoft.AspNetCore.Authorization;

namespace Company.Service.Api.Authentication;

public static class KeycloakAuthorizationExtensions
{
    public static IServiceCollection AddKeycloakRolePolicy(
        this IServiceCollection services,
        string policyName,
        string role)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(policyName);
        ArgumentException.ThrowIfNullOrWhiteSpace(role);

        services.AddAuthorization(options =>
            options.AddPolicy(policyName, policy =>
                policy.RequireAuthenticatedUser().RequireRole(role)));

        return services;
    }
}
