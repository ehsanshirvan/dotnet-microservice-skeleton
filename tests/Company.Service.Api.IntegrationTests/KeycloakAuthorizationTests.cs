using System.Security.Claims;
using Company.Service.Api.Authentication;
using Company.Service.Api.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

public sealed class KeycloakAuthorizationTests
{
    [Fact]
    public void CurrentUserServiceReadsIdentityAndDistinctRolesFromCurrentRequest()
    {
        var context = new DefaultHttpContext();
        var identity = new ClaimsIdentity("Bearer");
        identity.AddClaim(new Claim("sub", "user-123"));
        identity.AddClaim(new Claim("preferred_username", "alice"));
        identity.AddClaim(new Claim("email", "alice@example.com"));
        identity.AddClaim(new Claim("roles", "orders.read"));
        identity.AddClaim(new Claim("roles", "orders.read"));
        identity.AddClaim(new Claim("roles", "orders.write"));
        context.User = new ClaimsPrincipal(identity);

        var accessor = new HttpContextAccessor { HttpContext = context };
        var service = new CurrentUserService(accessor, Options.Create(new KeycloakOptions()));

        Assert.True(service.IsAuthenticated);
        Assert.Equal("user-123", service.UserId);
        Assert.Equal("alice", service.Username);
        Assert.Equal("alice@example.com", service.Email);
        Assert.Equal(new[] { "orders.read", "orders.write" }, service.Roles);
        Assert.True(service.HasRole("orders.read"));
        Assert.False(service.HasRole("admin"));
    }

    [Fact]
    public void CurrentUserServiceIsAnonymousOutsideAnAuthenticatedRequest()
    {
        var service = new CurrentUserService(
            new HttpContextAccessor(),
            Options.Create(new KeycloakOptions()));

        Assert.False(service.IsAuthenticated);
        Assert.Null(service.UserId);
        Assert.Null(service.Username);
        Assert.Null(service.Email);
        Assert.Empty(service.Roles);
        Assert.False(service.HasRole("admin"));
    }

    [Fact]
    public async Task RolePolicyRequiresAuthenticationAndTheRequestedRole()
    {
        var services = new ServiceCollection();
        services.AddKeycloakRolePolicy("OrdersRead", "orders.read");
        using var provider = services.BuildServiceProvider();
        var policyProvider = provider.GetRequiredService<IAuthorizationPolicyProvider>();
        var policy = await policyProvider.GetPolicyAsync("OrdersRead");

        Assert.NotNull(policy);
        Assert.Contains(policy.Requirements, requirement => requirement is DenyAnonymousAuthorizationRequirement);
        Assert.Contains(policy.Requirements,
            requirement => requirement is RolesAuthorizationRequirement roles
                && roles.AllowedRoles.Contains("orders.read", StringComparer.Ordinal));
    }
}
