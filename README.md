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

Daily rolling JSON files are written under `src/Company.Service.Api/Logs/Json` by default. The configured `Logging:Directory` remains the base log directory; JSON sinks always write into its `Json` child directory. This deliberately keeps the JSON stream separate from legacy text files that may already exist in the base directory, without deleting or modifying those files. Configure Filebeat/Logstash to watch `<Logging:Directory>/Json/*.log` (or the corresponding absolute path). Each file contains newline-delimited JSON (one complete JSON event per line):

- `application-.log`: non-request application events below Error.
- `requests-.log`: HTTP request summary events produced by Serilog request logging middleware.
- `errors-.log`: Error and Fatal events, including exceptions.

The JSON event includes `Timestamp`, `Level`, `MessageTemplate`, `RenderedMessage`, optional `Exception`, and a `Properties` object containing structured event properties such as `Application`, `SourceContext`, and (when tracing is enabled) `TraceId` and `SpanId`. Console output remains in its existing text format and receives all events at or above the configured minimum level. File retention defaults to 30 daily files. Configure the minimum level, log directory, and retention through the `Logging` section in `appsettings.json`. The `Logs/` directory is excluded from source control.

Do not write passwords, access tokens, secrets, or sensitive request/response payloads to logs. Request logging records method, path, status code, and elapsed time; it does not capture request or response bodies.

## Optional distributed tracing

OpenTelemetry distributed tracing is disabled by default. When enabled, the API records ASP.NET Core server spans, HttpClient client spans, and application spans from the configured Activity sources. This PR provides instrumentation and W3C Trace Context propagation only: it does not export spans, require a collector endpoint, or send telemetry to an external destination. Metrics and Logs export are out of scope. The existing destinations remain Console and the three daily rolling files. Console keeps its existing text template (including the trace/span display when tracing is enabled); file events use JSON and carry `TraceId` and `SpanId` as structured properties.

The resource uses the canonical `Application:Name` value as `service.name`, `OpenTelemetry:ServiceVersion` as `service.version`, and `OpenTelemetry:Environment` as `deployment.environment.name`. If Environment is empty, the host environment name is used.

| Key | Purpose | Default |
| --- | --- | --- |
| `OpenTelemetry:Enabled` | Enable tracing instrumentation | `false` |
| `OpenTelemetry:ServiceVersion` | Resource service version | `1.0.0` |
| `OpenTelemetry:Environment` | Deployment environment resource attribute | host environment |
| `OpenTelemetry:SamplingStrategy` | `AlwaysOn`, `AlwaysOff`, `TraceIdRatioBased`, or `ParentBased` | `ParentBased` |
| `OpenTelemetry:SamplingRatio` | Ratio for ratio-based and parent-based root sampling | `1.0` |
| `OpenTelemetry:AspNetCoreEnabled` | Collect inbound ASP.NET Core spans | `true` |
| `OpenTelemetry:HttpClientEnabled` | Collect outbound HttpClient spans | `true` |
| `OpenTelemetry:ActivitySourceNames` | Application ActivitySource names to listen to | `Company.Service.Api` |

For custom spans, use the .NET `ActivitySource` API and register the source name in `OpenTelemetry:ActivitySourceNames`:

```csharp
private static readonly ActivitySource ActivitySource = new("Company.Service.Api");

using var activity = ActivitySource.StartActivity("orders.process");
activity?.SetTag("order.operation", "process");
```

Keep tags low-cardinality and do not attach credentials, tokens, personal data, or sensitive business payloads. W3C Trace Context is used for HTTP propagation. The OpenTelemetry SDK and instrumentation packages are infrastructure dependencies of the API only; Application and Domain do not reference OpenTelemetry packages. OTLP export and collector-specific endpoint/protocol settings belong in a separate follow-up once the deployment contract is confirmed.

## Optional HashiCorp Vault configuration

Vault integration is disabled by default. When enabled, the API loads one KV v2 secret during the pre-DI configuration bootstrap using the AppRole flow implemented by this integration. These are implementation choices for this optional provider, not a declaration of an organization-wide Vault authentication or secret-path standard. The loaded values become part of `IConfiguration`, so existing options binding and service registration can consume them without depending on Vault types.

Configure non-sensitive settings in `appsettings.json` or environment-specific configuration:

| Key | Purpose | Default |
| --- | --- | --- |
| `Vault:Enabled` | Enable the provider | `false` |
| `Vault:Address` | Vault base URL | — |
| `Vault:MountPath` | KV v2 mount name | `secret` |
| `Vault:SecretPath` | Secret path below the mount | `application` |
| `Vault:KeyPrefix` | Optional prefix for imported configuration keys | empty |
| `Vault:FailOnError` | Stop startup if Vault cannot be read | `true` |

Supply `Vault:RoleId` and `Vault:SecretId` through the deployment secret mechanism, for example `Vault__RoleId` and `Vault__SecretId` environment variables. Never commit AppRole credentials. Use HTTPS for non-local Vault endpoints; HTTP is accepted only for loopback development.

The bootstrap reads the current configuration snapshot, then places the Vault source below environment-variable and command-line sources. Those deployment-level values therefore override Vault values. The provider calls `auth/approle/login`, reads `v1/{mount}/data/{path}`, and imports only the KV v2 `data.data` object. Nested objects become colon-delimited .NET configuration keys. For example, a secret containing `{"ConnectionStrings":{"Redis":"..."}}` supplies `ConnectionStrings:Redis`. KV metadata is not imported. Use `KeyPrefix` to avoid collisions, e.g. `Services:Orders`.

Vault is read once during startup; configuration changes require a process restart. The AppRole token is held only in memory for the read and is not logged or persisted. Automatic HTTP redirects are disabled for the credential-bearing Vault requests. This startup-only provider does not implement live reload or token renewal. With `FailOnError=true`, Vault authentication, connectivity, or response/read errors fail startup with a sanitized message. Set it to `false` only when the service is explicitly allowed to start without Vault-provided values; invalid local Vault settings still fail fast. No Vault registration or gateway discovery is performed by this integration.

## Build and run

```sh
dotnet build Company.Service.sln -c Release
dotnet run --project src/Company.Service.Api
```

Local builds target .NET 10 by default. This repository uses Git SHA-256; build its source checkout with .NET SDK 11.0.100, then run tests against the selected .NET 8, 10 or 11 runtime (including ASP.NET Core). Older SDKs can fail Git object-format or SourceLink checks. Use `-p:SkeletonTargetFramework=net8.0` or `-p:SkeletonTargetFramework=net11.0` to select the other targets. The project default is unchanged and does not decide the Backstage form default. No business endpoints or Backstage YAML are included.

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

## Optional API idempotency

HTTP idempotency is disabled by default and uses Redis as its only storage provider; it does not create Oracle tables, EF Core entities, or migrations. Enable Redis using the existing `ConnectionStrings:Redis` and `RedisCache:InstanceName` settings, then set `Idempotency:Enabled` to `true`. Redis is shared by service instances and is used through the standard `IDistributedCache` abstraction. The RedLock.net provider is registered for distributed coordination and its Redis connection is created lazily on the first idempotent request.

All application-owned settings are bound once to the strongly typed `ServiceIdempotencyOptions` using the repository's `BindAtStartup` convention and validated at startup. Runtime consumers use `IOptions<T>`; no controller reads `IConfiguration`.

| Key | Purpose | Default |
| --- | --- | --- |
| `Idempotency:Enabled` | Register idempotency services | `false` |
| `Idempotency:HeaderKeyName` | Request key header | `Idempotency-Key` |
| `Idempotency:RetentionPeriod` | Redis retention period | `2.00:00:00` |
| `Idempotency:DistributedCacheKeysPrefix` | Service-specific Redis key prefix | `Company.Service.Api:Idempotency:` |
| `Idempotency:DistributedLockTimeout` | Distributed lock acquisition timeout | `00:00:05` |
| `Idempotency:CacheOnlySuccessResponses` | Cache only 2xx responses | `true` |
| `Idempotency:IsIdempotencyOptional` | Allow missing keys on opted-in actions | `false` |

Apply `[Idempotent(UseIdempotencyOption = true)]` only to controller actions whose write operation has an approved idempotency contract (normally POST or PATCH). The feature is opt-in: endpoints without the attribute are unchanged. The global options supply the header, retention, key prefix, success-response policy and distributed-lock timeout. Do not apply the attribute to an entire controller unless every write action on it is intended to be idempotent. Ensure response DTOs meet the library's serialization requirements; the library documents `[Serializable]` for cached response types. Use a unique key per logical operation and do not reuse it for a different request payload.

Redis is the source of truth for the idempotency response cache. Configure Redis persistence, availability, access controls and an eviction policy appropriate for this data; an eviction or loss of Redis state can allow a later retry to execute again. The lock coordinates concurrent requests across service instances, but this mechanism does not provide an atomic transaction between Redis and an independent business database or external side effect. For critical workflows, the business operation still needs its own transactional/outbox or downstream idempotency protection. Redis is not a substitute for exactly-once business processing.

`Idempotency` remains disabled unless explicitly enabled, and startup fails if it is enabled without a registered distributed cache. No Redis connection is opened by options validation.

## Request validation

The API registers public FluentValidation validators from its own assembly. For a request DTO, define an `AbstractValidator<TRequest>` alongside the API feature and inject `IValidator<TRequest>` into its controller. Call `ValidateAsync(request, cancellationToken)` before invoking the use case. If validation fails, add the field errors to `ModelState` and return `ValidationProblem(ModelState)` for the standard HTTP 400 response. MVC's automatic model-binding validation is unchanged.

This does not require MediatR or register validators from other projects. If a use case needs independent validation, register its validators where that use case is composed and run those rules once at the application boundary.

## Controller JSON

MVC controllers use Newtonsoft.Json for request and response JSON with the framework's default settings. The Minimal API JSON settings are unchanged. Development Swagger uses Newtonsoft.Json contracts to document controller DTOs.

## API DTO mapping

The API registers AutoMapper and discovers profiles in its own assembly. Put a profile next to the controller contracts it maps, inject `IMapper` where the mapping is used, and test the configuration and the resulting DTO. Domain and Application do not depend on AutoMapper for HTTP contracts.

When a license key is required, provide `AUTOMAPPER_LICENSE_KEY` through the approved deployment secret mechanism. Do not commit the key. See [AutoMapper license configuration](https://docs.automapper.io/en/v17.0.0/License-configuration.html).

## Outbound HTTP and resilience

1. Define the interface used by the use case in Application. Implement it in Infrastructure as a concrete class with one public constructor taking exactly one `HttpClient` (DI can supply other parameters).
2. Implement `IExternalService` and apply `[ExternalService(typeof(IYourPort), "your-service")]` to the implementation. Use a unique contract and case-insensitively unique service name using ASCII letters, digits, hyphens or underscores.
3. Add that client's `ExternalHttp:Clients:<service-name>:BaseUrl`. Use a valid absolute HTTP(S) URL with no credentials, query, or fragment; the registrar appends an ending slash if needed. Send relative resource paths without a leading slash to preserve any base path. Inject the interface, not the class or `IHttpClientFactory`.
4. The composition root already scans Infrastructure. If adapters move to another explicitly owned assembly, list that assembly in the same `AddExternalServices` call. Do not separately register typed implementations, call `AddHttpClient`, apply retry elsewhere, or retain transient typed clients in singletons.

Every discovered client has one named `IHttpClientFactory` registration linked to a transient typed client. There are no sample clients in production, no global handler and no network calls during registration. If no adapter is defined, leave `ExternalHttp:Clients` empty.

Example service settings (illustrative only; do not copy this endpoint into a real service):

```json
{
  "ExternalHttp": {
    "Default": {
      "MaxRetryAttempts": 3,
      "RetryDelay": "00:00:02",
      "BackoffType": "Exponential",
      "UseJitter": true,
      "AttemptTimeout": "00:00:10",
      "TotalTimeout": "00:00:30",
      "FailureRatio": 0.1,
      "MinimumThroughput": 100,
      "SamplingDuration": "00:00:30",
      "BreakDuration": "00:00:05",
      "PermitLimit": 1000
    },
    "Clients": {
      "your-service": {
        "BaseUrl": "https://service.example.invalid/api/",
        "Resilience": { "MaxRetryAttempts": 1, "BackoffType": "Linear" }
      }
    }
  }
}
```

The skeleton ships the full baseline in the API's `appsettings.json`; every default value must be provided. Absent overrides inherit the effective service-wide default. Backoff types: `Constant`, `Linear`, `Exponential`. Durations use the .NET `TimeSpan` format. A client with `"OptOut": true` cannot also specify a `Resilience` override; it bypasses all Polly strategies and keeps a finite `HttpClient.Timeout` equal to the global total timeout. A client with `MaxRetryAttempts: 0` skips retries but retains its limiter, breaker and timeout strategies.

The single pipeline orders total timeout → concurrency limiter (no queue) → retry → circuit breaker → attempt timeout. The limiter covers the whole logical call, including retry waits; breaker state counts attempts and is scoped to the client's unique name, even if another client shares the origin. Only GET, HEAD, OPTIONS and TRACE can retry; other methods (including custom ones) are never retried. The native HTTP predicates handle transient failures (including 408, 429, 5xx and selected transport/timeout exceptions), and `Retry-After` remains bounded by the total deadline. Caller cancellation is not a retry. The protected client's own timeout is infinite so it does not compete with the handler budget; pass a cancellation token and budget subsequent response-body consumption separately. No fallback or automatic non-HTTP policy is configured.

The built-in logger and Polly meter (`Polly`, for example `resilience.polly.strategy.events`) expose structured events for local diagnostics. A deployment that already configures OpenTelemetry can subscribe to that meter with `AddMeter("Polly")` and enable HttpClient instrumentation for traces. This skeleton adds no OTel exporter, collector or metrics endpoint. Do not put credentials or sensitive business fields in URLs, headers logged by custom code, or labels.

### Migrating from manual Polly registration

Remove calls to `AddServiceHttpResilience(totalTimeout, attemptTimeout, maxRetries, retryDelay)` and the corresponding manual `AddHttpClient` registration. Mark the typed adapter and move those four settings to `ExternalHttp:Clients:<name>:Resilience`; they map to `TotalTimeout`, `AttemptTimeout`, `MaxRetryAttempts`, and `RetryDelay`. Inject its inward-facing port. The old extension is removed; don't combine this registrar with another Polly pipeline. Named clients now also get a breaker and concurrency limit by default; review their per-dependency values before migration. Retry delay, jitter, safe-method filtering and timeout behavior remain supported, but there is no shared global behavior.

## Configuration and architecture verification

Application-owned settings are strongly typed startup options. Bind application settings in their owning registration and validate required settings before serving traffic. Runtime consumers normally inject `IOptions<T>`; the options model itself is a plain class. Apply configuration changes by restarting the process. Vault is a documented pre-DI exception: it validates a typed bootstrap model before adding its configuration source. See the [engineering standard](skillstandard/SKILL.md) for rules and scope. Do not inject `IConfiguration` into controllers, use cases or consuming services. Use `IOptionsSnapshot<T>` only for an explicitly scoped reload use case and `IOptionsMonitor<T>` only when intentionally supporting live updates; neither is needed for startup-only settings. Client options bind by dictionary name, not as separate Microsoft Named Options: global defaults, sparse client overrides, and discovered names are validated together as one startup snapshot. Startup validates the constructor shape and checks that required dependencies are registered, without invoking adapter constructors or DI factories. This does not prove arbitrary factory behavior or transitive dependency graphs; integration tests verify actual typed-client resolution.

The existing Logging, Application, Redis and inbound Rate Limiting configuration paths are unchanged. Invalid logging settings now fail startup rather than silently reverting to defaults. Redis remains optional and lazy; its connection is not opened by configuration validation. Oracle still accepts caller-supplied values; it does not bind appsettings itself.

The solution test command runs both the API integration tests and `Company.Service.ArchitectureTests`, just as CI does. To run one matrix combination locally:

```sh
dotnet test Company.Service.sln -c Release -p:SkeletonTargetFramework=net10.0 -p:EnableCqrs=false
```

To rerun only the architecture tests for that same combination:

```sh
dotnet test tests/Company.Service.ArchitectureTests -c Release -p:SkeletonTargetFramework=net10.0 -p:EnableCqrs=false
```

The public skeleton GitHub Actions matrix builds and tests both suites for .NET 8, 10 and 11 with CQRS off/on. It is not the eventual GitLab/Bitbucket deployment flow. Check failures stop the corresponding CI job; making those checks required for merge is a separate repository-settings policy.

ArchUnitNET checks compiled layer and controller dependencies. Narrow IL rules cover direct configuration calls and signatures, direct HTTP client creation/registration and resilience stacking, marker/attribute presence, in-repo base class naming, and singleton registrations with direct `IOptionsSnapshot<T>` dependencies where the implementation type is known. The existing `CLEAN001` check still guards project references. These rules cannot prove indirect or dynamic registrations, arbitrary factory or Autofac lifetime captures, reflection, service-locator access, or dependencies erased by optimization. Runtime tests cover real Autofac typed resolution and handler behavior; consider a Roslyn semantic analyzer for earlier source-level feedback on direct API/constructor usage. Without an attribute, marker, or recognizable typed constructor, the runtime scanner cannot infer an adapter's intent.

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
