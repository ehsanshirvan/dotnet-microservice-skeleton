using System.Security.Claims;
using Company.Service.Api.Configuration;
using Microsoft.AspNetCore.Http;
using IdempotentAPI.Filters;
using Microsoft.Extensions.Options;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

public sealed class IdempotencyKeyScopeMiddlewareTests
{
    [Fact]
    public async Task SameKeyIsScopedToAuthenticatedSubjectAndRoute()
    {
        var context = CreateContext("user-1", "/api/v1/orders");
        var middleware = new IdempotencyKeyScopeMiddleware(_ => Task.CompletedTask, Options.Create(new ServiceIdempotencyOptions { Enabled = true }));
        await middleware.InvokeAsync(context);
        var scopedKey = context.Request.Headers["Idempotency-Key"].ToString();
        Assert.NotEqual("client-key", scopedKey);
        Assert.Equal(64, scopedKey.Length);

        var secondContext = CreateContext("user-2", "/api/v1/orders");
        await middleware.InvokeAsync(secondContext);
        Assert.NotEqual(scopedKey, secondContext.Request.Headers["Idempotency-Key"].ToString());

        var thirdContext = CreateContext("user-1", "/api/v1/payments");
        await middleware.InvokeAsync(thirdContext);
        Assert.NotEqual(scopedKey, thirdContext.Request.Headers["Idempotency-Key"].ToString());
    }

    [Fact]
    public async Task RejectsIdempotencyKeyWithoutAuthenticatedSubject()
    {
        var context = CreateContextWithoutSubject();
        var middleware = new IdempotencyKeyScopeMiddleware(_ => Task.CompletedTask, Options.Create(new ServiceIdempotencyOptions { Enabled = true }));
        await middleware.InvokeAsync(context);
        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
    }

    private static DefaultHttpContext CreateContext(string subject, string path)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = path;
        context.Request.Headers["Idempotency-Key"] = "client-key";
        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", subject)], "test"));
        context.SetEndpoint(CreateIdempotentEndpoint());
        return context;

    }

    private static DefaultHttpContext CreateContextWithoutSubject()
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/api/v1/orders";
        context.Request.Headers["Idempotency-Key"] = "client-key";
        context.SetEndpoint(CreateIdempotentEndpoint());
        return context;
    }

    private static Endpoint CreateIdempotentEndpoint() =>
        new(_ => Task.CompletedTask, new EndpointMetadataCollection(new IdempotentAttribute { Enabled = true }), "idempotent-test");
    }
}