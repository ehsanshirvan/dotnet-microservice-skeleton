using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.EnvironmentVariables;

namespace Company.Service.Infrastructure.Secrets;

public static class VaultConfigurationExtensions
{
    /// <summary>
    /// Adds the configured HashiCorp Vault KV v2 secret as a configuration source.
    /// AppRole credentials must be supplied outside source-controlled configuration.
    /// Environment variables and command-line values retain higher precedence.
    /// </summary>
    public static IConfigurationBuilder AddHashiCorpVault(this IConfigurationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        using var configuration = builder.Build();
        var options = VaultOptions.FromConfiguration(configuration);
        if (!options.Enabled)
            return builder;

        var source = new VaultConfigurationSource(options);
        var environmentSourceIndex = -1;
        for (var index = 0; index < builder.Sources.Count; index++)
        {
            if (builder.Sources[index] is EnvironmentVariablesConfigurationSource)
                environmentSourceIndex = index;
        }

        builder.Sources.Insert(environmentSourceIndex < 0 ? builder.Sources.Count : environmentSourceIndex, source);
        return builder;
    }

    private sealed class VaultConfigurationSource(VaultOptions options) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) => new VaultConfigurationProvider(options);
    }
}