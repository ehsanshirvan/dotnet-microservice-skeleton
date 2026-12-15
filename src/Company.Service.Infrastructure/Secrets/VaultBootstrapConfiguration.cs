using Microsoft.Extensions.Configuration;

namespace Company.Service.Infrastructure.Secrets;

/// <summary>
/// The narrowly-scoped pre-DI configuration bootstrap for Vault.
/// It reads the current configuration snapshot, then inserts Vault below
/// environment-variable and command-line providers.
/// </summary>
public static class VaultBootstrapConfiguration
{
    public static IConfigurationBuilder AddHashiCorpVault(this IConfigurationBuilder builder)
    {
        return AddHashiCorpVault(builder, testHandler: null);
    }

    internal static IConfigurationBuilder AddHashiCorpVault(
        IConfigurationBuilder builder, HttpMessageHandler? testHandler)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var options = ReadOptions(builder);
        options.Validate();
        if (!options.Enabled)
            return builder;

        var source = new VaultConfigurationSource(options, testHandler);
        var overrideSourceIndex = -1;
        for (var index = 0; index < builder.Sources.Count; index++)
        {
            var sourceName = builder.Sources[index].GetType().Name;
            if (sourceName is "EnvironmentVariablesConfigurationSource" or "CommandLineConfigurationSource")
            {
                overrideSourceIndex = index;
                break;
            }
        }

        builder.Sources.Insert(
            overrideSourceIndex < 0 ? builder.Sources.Count : overrideSourceIndex,
            source);
        return builder;
    }

    private static VaultOptions ReadOptions(IConfigurationBuilder builder)
    {
        var configuration = builder.Build();
        try
        {
            var section = configuration.GetSection(VaultOptions.SectionName);
            return new VaultOptions
            {
                Enabled = section.GetValue<bool>(nameof(VaultOptions.Enabled)),
                Address = section[nameof(VaultOptions.Address)],
                RoleId = section[nameof(VaultOptions.RoleId)],
                SecretId = section[nameof(VaultOptions.SecretId)],
                MountPath = section[nameof(VaultOptions.MountPath)] ?? "secret",
                SecretPath = section[nameof(VaultOptions.SecretPath)] ?? "application",
                KeyPrefix = section[nameof(VaultOptions.KeyPrefix)] ?? "",
                FailOnError = section.GetValue(nameof(VaultOptions.FailOnError), true)
            };
        }
        finally
        {
            // ConfigurationManager is both the live builder and root; never dispose the host's configuration.
            if (!ReferenceEquals(configuration, builder) && configuration is IDisposable disposable)
                disposable.Dispose();
        }
    }

    private sealed class VaultConfigurationSource(
        VaultOptions options, HttpMessageHandler? testHandler) : IConfigurationSource
    {
        public IConfigurationProvider Build(IConfigurationBuilder builder) =>
            new VaultConfigurationProvider(options, testHandler);
    }
}
