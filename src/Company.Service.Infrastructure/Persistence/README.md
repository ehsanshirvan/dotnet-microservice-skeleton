# Oracle EF Core persistence

This opt-in module ships on .NET 8 (EF Core 8) and .NET 10 (EF Core 10). The .NET 11 build does not include this module or any Oracle/EF Core packages. The skeleton starts without a database or connection string on all targets.

When your service has its own `DbContext`, register it at the API composition root by calling `builder.Services.AddOraclePersistence<YourDbContext>(connectionString, compatibility)` from `Company.Service.Infrastructure.Persistence`. Resolve the connection string at runtime from configuration backed by an approved secret store; do not commit credentials. Select `OracleSQLCompatibility` explicitly for your actual database, for example `DatabaseVersion19` for Oracle Database 19c. This selection can affect generated SQL and column mappings.

The module registers a scoped context; it does not open a database connection at startup, create a schema, apply migrations, or register a readiness dependency. Keep the concrete context and mappings in Infrastructure. Add Application interfaces only for persistence operations needed by real use cases. Test against a disposable Oracle instance before certifying application queries or migrations.
