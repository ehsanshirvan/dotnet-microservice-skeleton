using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Oracle.ManagedDataAccess.Client;

namespace Company.Service.Infrastructure.Persistence;

public static class OraclePersistence
{
    /// <summary>Registers a scoped application-supplied DbContext with Oracle.</summary>
    public static IServiceCollection AddOraclePersistence<TContext>(
        this IServiceCollection services,
        string connectionString,
        OracleSQLCompatibility compatibility)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("Supply an Oracle connection string from configuration or secrets.", nameof(connectionString));
        }

        if (!Enum.IsDefined(compatibility))
        {
            throw new ArgumentOutOfRangeException(nameof(compatibility), "Select a supported Oracle SQL compatibility level.");
        }

        try
        {
            _ = new OracleConnectionStringBuilder(connectionString);
        }
        catch (Exception exception) when (exception is ArgumentException or OracleException)
        {
            // Provider parse errors can include the original input. Never propagate it.
            throw new ArgumentException("The Oracle connection string is malformed. Check its format in configuration.", nameof(connectionString));
        }

        return services.AddDbContext<TContext>(options =>
            options.UseOracle(connectionString, oracle => oracle.UseOracleSQLCompatibility(compatibility)));
    }
}
