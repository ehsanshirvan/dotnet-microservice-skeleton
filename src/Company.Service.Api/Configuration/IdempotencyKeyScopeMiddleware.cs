using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using IdempotentAPI.Filters;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace Company.Service.Api.Configuration;

public sealed class IdempotencyKeyScopeMiddleware(RequestDelegate next, IOptions<ServiceIdempotencyOptions> options)
{
    private readonly ServiceIdempotencyOptions _options = options.Value;

    public async Task InvokeAsync(HttpContext context)
    {
        var idempotentAction = context.GetEndpoint()?.Metadata.GetMetadata<IdempotentAttribute>();
        if (!_options.Enabled || idempotentAction is not { Enabled: true }
            || (context.Request.Method != HttpMethods.Post && context.Request.Method != HttpMethods.Patch)
            || !context.Request.Headers.TryGetValue(_options.HeaderKeyName, out var keys))
        {
            await next(context);
            return;
        }

        if (keys.Count != 1 || string.IsNullOrWhiteSpace(keys[0]))
        {
            await next(context);
            return;
        }

        var subject = context.User.FindFirst("sub")?.Value
            ?? context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrWhiteSpace(subject))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var tenant = string.IsNullOrWhiteSpace(_options.TenantClaimType)
            ? string.Empty
            : context.User.FindFirst(_options.TenantClaimType)?.Value;
        if (!string.IsNullOrWhiteSpace(_options.TenantClaimType) && string.IsNullOrWhiteSpace(tenant))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var scopedValue = string.Join("\n", subject, tenant, context.Request.Method, context.Request.Path, context.Request.QueryString, keys[0]);
        var scopedKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scopedValue)));
        context.Request.Headers[_options.HeaderKeyName] = scopedKey;
        await next(context);
    }
}