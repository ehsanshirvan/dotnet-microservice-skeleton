using System.Security.Claims;
using Company.Service.Api.Configuration;
using IdempotentAPI.Filters;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

public sealed class IdempotencyKeyScopeMiddlewareTests
{
    [Fact]
    public async Task SameKeyIsScopedToAuthenticatedSubjectAndRoute()
    {
        var middleware = new IdempotencyKeyScopeMiddleware(_ => Task.CompletedTask, Options.Create(new ServiceIdempotencyOptions { Enabled = true }));
        var first = CreateContext("user-1", "/api/v1/orders");
        await middleware.InvokeAsync(first);
        var scopedKey = first.Request.Headers["Idempotency-Key"].ToString();
        Assert.NotEqual("client-key", scopedKey);
        Assert.Equal(64, scopedKey.Length);

        var second = CreateContext("user-2", "/api/v1/orders");
        await middleware.InvokeAsync(second);
        Assert.NotEqual(scopedKey, second.Request.Headers["Idempotency-Key"].ToString());

        var third = CreateContext("user-1", "/api/v1/payments");
        await middleware.InvokeAsync(third);
        Assert.NotEqual(scopedKey, third.Request.Headers["Idempotency-Key"].ToString());
    }

    [Fact]
    public async Task DoesNotChangeRequestsWithoutIdempotencyAttribute()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Headers["Idempotency-Key"] = "client-key";
        var middleware = new IdempotencyKeyScopeMiddleware(_ => Task.CompletedTask, Options.Create(new ServiceIdempotencyOptions { Enabled = true }));
        await middleware.InvokeAsync(context);
        Assert.Equal("client-key", context.Request.Headers["Idempotency-Key"].ToString());
    }

    [Fact]
    public async Task RejectsIdempotencyKeyWithoutAuthenticatedSubjectOnOptedInAction()
    {
        var context = CreateContext(null, "/api/v1/orders");
        var middleware = new IdempotencyKeyScopeMiddleware(_ => Task.CompletedTask, Options.Create(new ServiceIdempotencyOptions { Enabled = true }));
        await middleware.InvokeAsync(context);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
    }

    private static DefaultHttpContext CreateContext(string? subject, string path)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = path;
        context.Request.Headers["Idempotency-Key"] = "client-key";
        context.User = new ClaimsPrincipal(new ClaimsIdentity(subject is null ? [] : [new Claim("sub", subject)], "test"));
        context.SetEndpoint(new Endpoint(_ => Task.CompletedTask,
            new EndpointMetadataCollection(new IdempotentAttribute { Enabled = true }), "idempotent-test"));
        return context;
    }
}