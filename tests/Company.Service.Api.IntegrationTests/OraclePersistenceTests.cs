using System.Data;
using Company.Service.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Company.Service.Api.IntegrationTests;

public sealed class OraclePersistenceTests
{
    [Fact]
    public void RegistersScopedOracleContextAndBuildsSqlWithoutOpeningConnection()
    {
        // Test-only, nonfunctional loopback endpoint. The test never opens it.
        const string connectionString = "User Id=probe;Password=probe;Data Source=127.0.0.1:1/probe";
        var services = new ServiceCollection();
        services.AddOraclePersistence<ProbeContext>(connectionString, OracleSQLCompatibility.DatabaseVersion19);

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var firstScope = provider.CreateScope();
        using var secondScope = provider.CreateScope();
        var context = firstScope.ServiceProvider.GetRequiredService<ProbeContext>();

        Assert.Same(context, firstScope.ServiceProvider.GetRequiredService<ProbeContext>());
        Assert.NotSame(context, secondScope.ServiceProvider.GetRequiredService<ProbeContext>());
        Assert.Equal("Oracle.EntityFrameworkCore", context.Database.ProviderName);
        Assert.Equal("EF_METADATA_PROBE", context.Model.FindEntityType(typeof(ProbeRecord))?.GetTableName());
        Assert.Contains("EF_METADATA_PROBE", context.Set<ProbeRecord>().Where(record => record.Id == 1).ToQueryString());
        Assert.Equal(ConnectionState.Closed, context.Database.GetDbConnection().State);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("must-not-be-logged")]
    [InlineData("must-not-be-logged=probe")]
    public void RejectsMissingOrMalformedConnectionStringWithoutEchoingIt(string connectionString)
    {
        var exception = Assert.Throws<ArgumentException>(() => new ServiceCollection()
            .AddOraclePersistence<ProbeContext>(connectionString, OracleSQLCompatibility.DatabaseVersion19));

        Assert.Equal("connectionString", exception.ParamName);
        Assert.Contains("Oracle connection string", exception.Message);
        Assert.DoesNotContain("must-not-be-logged", exception.ToString());
        Assert.Null(exception.InnerException);
    }

    [Fact]
    public void RejectsUnsupportedCompatibilityLevel()
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => new ServiceCollection()
            .AddOraclePersistence<ProbeContext>("Data Source=probe", (OracleSQLCompatibility)(-1)));

        Assert.Equal("compatibility", exception.ParamName);
    }

    private sealed class ProbeContext(DbContextOptions<ProbeContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder builder) =>
            builder.Entity<ProbeRecord>().ToTable("EF_METADATA_PROBE");
    }

    private sealed class ProbeRecord
    {
        public int Id { get; set; }
    }
}
