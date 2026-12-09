# .NET microservice skeleton

Four service layers. A project may directly reference only the layers in this table.

| Layer | Responsibility | Allowed project references |
| --- | --- | --- |
| Domain | Business rules and domain types | None |
| Application | Use cases and interfaces needed by use cases | Domain |
| Infrastructure | Implementations of application interfaces, e.g. persistence | Application, Domain when needed |
| Api | HTTP entry point and dependency registration (composition root) | Application, Infrastructure |

The API should only use infrastructure types to register implementations, not call them directly from endpoints. `Program.cs` stays small: keep implementation and configuration details in the layer that owns them. The build rejects disallowed project references with `CLEAN001`; it does not inspect method calls or NuGet dependencies. Check those, focused tests, and unintended scope changes in PR review.

## Where new types belong

- **Interfaces:** Put an interface next to the code that needs it. A use case's port, such as `IOrderRepository`, belongs in `Application`; its implementation belongs in `Infrastructure`. Put an interface in `Domain` only when it expresses a domain rule.
- **DTOs:** HTTP request and response types belong in `Api`. Use-case inputs and outputs belong in `Application`. Map between them at the API boundary when the contracts need to evolve separately. Do not duplicate identical types just to satisfy a folder structure.
- **Persistence:** Put database implementations, `DbContext`, mappings and migrations under `Infrastructure/Persistence` when they are introduced. A separate persistence project is warranted only when it has a concrete need to build, ship, or be selected independently.
- **Shared code:** Do not create a catch-all `Common` or `Shared` layer. Keep a type with its owner even if several layers use it. If independent services need to share a public contract, evaluate a small, explicitly versioned `Contracts` project separately.

PR review checks ownership and leakage across boundaries, not just project references.

## Logging

The API configures Serilog at the composition root. Application code should depend only on the built-in `Microsoft.Extensions.Logging.ILogger<T>` abstraction; Domain has no logging dependency.

Daily rolling files are written under `src/Company.Service.Api/Logs` by default:

- `application-.log`: non-request application events below Error.
- `requests-.log`: HTTP request summary events produced by Serilog request logging middleware.
- `errors-.log`: Error and Fatal events, including exceptions.

Console output receives all events at or above the configured minimum level. File retention defaults to 30 daily files. Configure the minimum level, log directory, and retention through the `Logging` section in `appsettings.json`. The `Logs/` directory is excluded from source control.

Do not write passwords, access tokens, secrets, or sensitive request/response payloads to logs. Request logging records method, path, status code, and elapsed time; it does not capture request or response bodies.

## Build and run

```sh
dotnet build Company.Service.sln -c Release
dotnet run --project src/Company.Service.Api
```

Local builds target .NET 10 by default. With the corresponding SDK selected, pass `-p:SkeletonTargetFramework=net8.0` or `-p:SkeletonTargetFramework=net11.0` to build for the other requested template options. This is not a decision about the eventual Backstage form default. No business endpoints or Backstage YAML are included. Optional integrations require explicit configuration.

## Health probes

- `/health/live` only checks whether the HTTP process responds. It never runs dependency checks.
- `/health/ready` runs only checks registered with the `ready` tag. The skeleton has no external dependencies to probe yet, so it reports healthy when the API can respond. Register a `ready` check when a dependency is required to serve traffic.

Responses show the aggregate health status only, without dependency names or diagnostic details. An unhealthy check returns HTTP 503. Keep the probes internal to the deployment rather than forwarding them through a public gateway.

## API versioning and OpenAPI

Business controllers declare their supported versions and use an explicit URL segment, for example `/api/v1/<resource>`. Use the route pattern `api/v{version:apiVersion}/<resource>` together with `[ApiVersion]` and, when actions differ by version, `[MapToApiVersion]`. Missing or unsupported URL versions do not select a default version. The health probe routes remain unversioned.

In Development, Swagger UI is at `/swagger/index.html` and offers a separate document per discovered API version, such as `/swagger/v1/swagger.json`. Document paths contain the resolved version segment. Health probes are not part of these documents. Swagger is unavailable in other environments.

## Optional Redis cache

The service does not register Redis caching unless explicitly configured. Supply both `ConnectionStrings__Redis` (an externally provided StackExchange.Redis connection string) and `RedisCache__InstanceName` (a key prefix unique to the service and environment, for example `orders:production:`). Use a connection string with at least one endpoint. Its syntax is checked at startup without contacting Redis. Keep credentials outside the repository. Do not copy the example prefix unchanged across services.

Resolve the standard `IDistributedCache` from DI in the Infrastructure adapter that implements the consuming use case's port. The Redis cache is a singleton and connects lazily on the first cache operation. Decide cache keys, TTL, and outage behavior per use case; this optional cache is not a readiness dependency. It does not configure Redisson, distributed locks, or persistent application state.

## Request validation

The API registers public FluentValidation validators from its own assembly. For a request DTO, define an `AbstractValidator<TRequest>` alongside the API feature and inject `IValidator<TRequest>` into its controller. Call `ValidateAsync(request, cancellationToken)` before invoking the use case. If validation fails, add the field errors to `ModelState` and return `ValidationProblem(ModelState)` for the standard HTTP 400 response. MVC's automatic model-binding validation is unchanged.

This does not require MediatR or register validators from other projects. If a use case needs independent validation, register its validators where that use case is composed and run those rules once at the application boundary.

## Controller JSON

MVC controllers use Newtonsoft.Json for request and response JSON with the framework's default settings. The Minimal API JSON settings are unchanged. Development Swagger uses Newtonsoft.Json contracts to document controller DTOs.

## API DTO mapping

The API registers AutoMapper and discovers profiles in its own assembly. Put a profile next to the controller contracts it maps, inject `IMapper` where the mapping is used, and test the configuration and the resulting DTO. Domain and Application do not depend on AutoMapper for HTTP contracts.

When a license key is required, provide `AUTOMAPPER_LICENSE_KEY` through the approved deployment secret mechanism. Do not commit the key. See [AutoMapper license configuration](https://docs.automapper.io/en/v17.0.0/License-configuration.html).

## Optional outbound HTTP resilience

In Infrastructure, call `AddServiceHttpResilience(totalTimeout, attemptTimeout, maxRetries, retryDelay)` on the named or typed `IHttpClientBuilder` for a specific downstream dependency (namespace `Company.Service.Infrastructure.Http`). The API composition root can call that feature's registration. No clients or global handlers are registered by the skeleton.

Set the overall handler deadline and per-attempt timeout explicitly (10 ms minimum, one day maximum, attempt no longer than total). Set the number of retries (use 0 for timeouts only) and a base delay from zero up to the total budget. Retries use exponential backoff with jitter and respect `Retry-After` when supplied, within the overall deadline. The Microsoft HTTP transient-failure policy applies only to GET, HEAD, OPTIONS and TRACE; all other methods, including custom methods, are not retried. Use realistic budgets based on the downstream contract rather than treating the accepted bounds as recommendations.

The module sets the opted-in client's `HttpClient.Timeout` to infinite so it does not compete with the Polly handler budget; do not layer another handler or override this timeout unintentionally. Pass the caller's cancellation token and apply cancellation or a separate budget when reading the response body. There is no implicit circuit breaker, rate limit, or fallback.

## Optional CQRS

CQRS is disabled by default; the default build does not restore or include MediatR.
Build the solution with `dotnet build Company.Service.sln -p:EnableCqrs=true` to opt in.
Use the same property when running tests or publishing the opted-in service. This is a
build-time choice, not a setting in `appsettings.json`. A future Backstage template can
set this property from the generated service's CQRS choice. Use separate, clean publish
output directories when comparing builds with different choices.

When enabled, the API registers MediatR and discovers request handlers in Application.
Add actual commands, queries, and handlers there; keep Domain independent of MediatR.
There are no sample handlers or additional pipeline behaviors in production.
If your approved license requires a license key, supply it at runtime through the vendor's
`MEDIATR_LICENSE_KEY` environment variable via your deployment's secret management. Do not
put keys in source control.

## Optional inbound rate limiting

Each service can define named fixed-window policies in its own `appsettings.json`.
For example (illustrative values only):

```json
{
  "RateLimiting": {
    "Policies": {
      "orders-read": { "PermitLimit": 100, "WindowSeconds": 60 }
    }
  }
}
```

Invalid or incomplete policy values fail startup with the configuration key.
Both values must be positive integers. Apply a configured policy explicitly with
`[EnableRateLimiting("orders-read")]` on a controller or action (or
`.RequireRateLimiting("orders-read")` on an endpoint). There is no global policy
or default quota, and health and Swagger are not rate limited by the skeleton.
The name used on an endpoint must match a configured policy. An unknown policy
fails the request instead of letting it through without a limit.
One policy shares its budget across all requests to endpoints that opt into that
policy on the same instance; it is not partitioned by caller, tenant, or IP.

Each instance counts independently in memory. Excess requests are rejected without
queuing with HTTP 429 and a `Retry-After` header when the limiter supplies an
estimate. Changes to policy settings require a process restart, which also resets
the instance's counters.
