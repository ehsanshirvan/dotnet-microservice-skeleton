# .NET microservice skeleton

Four service layers. A project may directly reference only the layers in this table.

| Layer | Responsibility | Allowed project references |
| --- | --- | --- |
| Domain | Business rules and domain types | None |
| Application | Use cases and interfaces needed by use cases | Domain |
| Infrastructure | Implementations of application interfaces, e.g. persistence | Application, Domain when needed |
| Api | HTTP entry point and dependency registration (composition root) | Application, Infrastructure |

The API should only use infrastructure types to register implementations, not call them directly from endpoints. `Program.cs` stays small: keep implementation and configuration details in the layer that owns them. The build rejects disallowed project references with `CLEAN001`; it does not inspect method calls or NuGet dependencies. Check those, focused tests, and unintended scope changes in PR review.

```sh
dotnet build Company.Service.sln -c Release
dotnet run --project src/Company.Service.Api
```

Local builds target .NET 10 by default. With the corresponding SDK selected, pass `-p:SkeletonTargetFramework=net8.0` or `-p:SkeletonTargetFramework=net11.0` to build for the other requested template options. This is not a decision about the eventual Backstage form default. No integrations, endpoints, or Backstage YAML are part of this baseline.
