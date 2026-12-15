---
name: dotnet-skeleton-standard
description: Standards for coding, testing, and reviewing changes to the .NET microservice skeleton.
---

# .NET skeleton engineering standard

When working in this repository, act as a senior .NET engineer. Read the task, this file, the relevant section of [README](../README.md), and nearby implementation and tests before editing. Treat rules below as the default for new and changed code. An existing exception is not permission to copy it. Do not mix unrelated cleanup into a feature PR.

## Configuration and Options Pattern

- Every application-owned setting read from `appsettings*.json` has a strongly typed options model, a stable section name, explicit ownership, and documented defaults or required values. Framework-owned settings may use the framework's existing typed integration; do not wrap them without a reason.
- Keep `FooOptions` a plain bindable class. **Do not implement or inherit from `IOptions<FooOptions>` in the options class.** The framework supplies the wrapper; runtime consumers inject `IOptions<FooOptions>` and read `.Value`. Use `IValidateOptions<FooOptions>` for complex or cross-field validation, not as the options model.
- Bind once in the owning registration method. For the existing restart-only contract, use the repository's `BindAtStartup` for standard DI-backed settings, with `ValidateOnStart` for required or enabled features. Prefer built-in validation for simple constraints. Make validation errors identify the section/key and expected constraint; never echo raw values, credentials, or an unsanitized binder exception.
- Do not read `IConfiguration` or environment variables directly from controllers, use cases, or runtime service consumers. Composition-root registration and a feature's configuration binder may inspect sections to bind options or decide whether to register an opt-in feature. Domain and Application do not depend on host configuration.
- Do not add reload semantics by default. Choose `IOptionsSnapshot<T>` only for intentional scoped refresh, never in a singleton; choose `IOptionsMonitor<T>` only for explicit reload or named options needs. Do not capture scoped services in singletons, including through a factory. For named options, validate each registered name.
- **Vault bootstrap exception:** Vault must supply values before DI and before downstream options bind. Bind its local bootstrap input into a typed model and validate it before I/O, without creating a second DI container or injecting `IOptions<T>` into pre-DI code. Keep the exception confined to that path, sanitized, and tested. Keep disabled mode network-free; preserve precedence: application JSON < Vault < application environment variables and command line. The organizational Vault contract is not defined by this example provider.
- Keep deployment credentials and organization-specific settings out of source, examples, logs, URLs, and test fixtures. Use placeholders and synthetic test values. Prefer startup validation for local settings, not live calls to optional dependencies.

## Clean Architecture and composition

- Dependency direction is inward: Domain has no outer dependency; Application depends on Domain and owns use-case ports; Infrastructure implements external adapters and persistence; Api owns transport contracts and the composition root. Keep persistence under Infrastructure unless a separate provider boundary is explicitly needed and agreed. Put a type in its owning layer; do not introduce a catch-all Common/Shared project.
- Keep `Program.cs` readable as startup orchestration. Put module-specific registration, validation, and pipeline details in focused extensions; avoid moving code just to introduce a wrapper. Keep vendor libraries out of Domain and Application when they implement infrastructure or host concerns. CQRS/MediatR remains optional.
- Use composition over inheritance. Intentional base classes start with `Base`. Prefer small cohesive classes, descriptive names, explicit dependencies and clear control flow. Keep implementation details internal unless another assembly genuinely needs the type. Keep existing API contracts stable unless the task explicitly changes them. Remove dead or duplicate code; avoid empty abstractions, sample business logic, and production fixtures.
- For new or touched C# code, use file-scoped namespaces, four-space indentation, consistent braces, `PascalCase` for types and public members, `camelCase` for locals and parameters, and `_camelCase` for private instance fields. Prefer braces for multi-line control-flow bodies, explicit access modifiers, nullable annotations, and propagating `CancellationToken` on asynchronous I/O. Match neighboring code where mass reformatting would obscure the change.

## Existing platform decisions

- Use URL segment API versioning for HTTP business endpoints; health routes remain unversioned. MVC controller JSON uses Newtonsoft.Json. Swagger remains Development-only. Keep tests and probes out of production endpoints.
- Register a new outbound HTTP adapter through the existing typed-client discovery mechanism and its marker/attribute. Do not stack retries, manually add another handler registration for the same client, or construct runtime `HttpClient` directly. Keep per-client isolation, central defaults and explicit override/opt-out. Retry only the existing safe-method allowlist; do not retry writes or introduce fallback without a confirmed contract. Vault's pre-DI factory is a narrow exception, not a general registration pattern.
- Keep inbound Rate Limit per service, per instance, explicitly enabled by policy. Do not move it to the Gateway or invent a default global cap. Keep logging structured and do not log full request/response bodies, tokens, or secrets by default.
- Optional integrations stay opt-in. Do not invent issuer/audience/role conventions, credential delivery, Gateway routes, a telemetry sink, or database settings. Authentication and authorization remain separate; when JWT is enabled, signature, issuer, audience and expiration/lifetime checks must not be configurable off. Keep security fixes separate when appropriate.

## Tests and delivery

- Branch from current `main`; use one focused PR per task. Do not push directly to `main`, force-push shared branches, or merge without explicit maintainer approval. Consult [AGENTS.md](../AGENTS.md) for workflow.
- Add focused xUnit tests for behavior, including representative invalid and disabled paths where applicable. Test API and DI behavior through the real application host when testing wiring; stub external services or use local fixtures. Test startup configuration with realistic sources, prove sensitive values are not exposed, and keep architecture exceptions narrow with a regression test.
- Run the solution tests used by [CI](../.github/workflows/skeleton-compatibility.yml). The compatibility matrix is .NET 8/10/11 with CQRS off and on, using the workflow's selected build SDK and appropriate runtimes. Respect existing target-specific provider exclusions. Do not silently change target frameworks or versions. Run both integration and architecture tests; do not weaken rules to make tests pass.
- In the PR report, list scope and layer ownership, settings/defaults and migration implications, specific test results and the exact head, and what was not verified. Seek review after the final commit and green required checks. Keep unresolved team contracts separately visible; a technically approved disabled module is not approved for deployment.

Before delivery, re-read your diff: Is the smallest useful change in the right layer? Is each setting typed, validated and consumed at the intended lifetime? Are failure paths tested? If the business or deployment contract is unknown, stop short of guessing and ask the maintainer.
