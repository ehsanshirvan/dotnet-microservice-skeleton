# Repository instructions for coding agents

## Work on a branch

- Start from the latest `main` and use a separate branch or worktree for each task. Check open PRs for overlapping work; coordinate before editing the same files.
- Open a focused pull request into `main`. Do not push directly to `main`, force-push shared branches, or merge without explicit maintainer approval.
- Keep unrelated refactors out of the PR. Summarize the change, architecture impact, and the exact checks run; report any checks you could not run.

## Preserve Clean Architecture

- Follow the project-reference rules and type ownership in [README.md](README.md). Keep `Domain` independent. Define use-case ports in `Application`; keep external implementations and persistence in `Infrastructure`, HTTP contracts in `Api`, and `Program.cs` as a thin composition root.
- Do not add a catch-all `Common` or `Shared` layer. Avoid new dependencies or organizational integrations without a confirmed requirement. Work on the .NET skeleton before adding Backstage YAML.
- Never commit credentials, secrets, or internal organizational values to this public repository.

## Verify changes

- Build with `dotnet build Company.Service.sln -c Release`. The `CLEAN001` guard rejects disallowed project references.
- Add focused xUnit tests for new behavior and run `dotnet test` once test projects are present. For changes affecting target compatibility, check .NET 8, 10, and 11 using the `SkeletonTargetFramework` override and the corresponding SDK.
