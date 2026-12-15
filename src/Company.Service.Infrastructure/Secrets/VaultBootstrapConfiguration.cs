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
        var environmentSourceIndex = -1;
        var commandLineSourceIndex = -1;
        for (var index = 0; index < builder.Sources.Count; index++)
        {
            var configurationSource = builder.Sources[index];
            if (IsApplicationEnvironmentVariablesSource(configurationSource))
                environmentSourceIndex = index;
            else if (configurationSource.GetType().Name == "CommandLineConfigurationSource")
                commandLineSourceIndex = index;
        }

        // Host environment sources (for example DOTNET_ and ASPNETCORE_) precede appsettings.
        // Insert immediately before application overrides, not before those Host sources.
        var overrideIndexes = new[] { environmentSourceIndex, commandLineSourceIndex }
            .Where(index => index >= 0);
        var insertIndex = overrideIndexes.DefaultIfEmpty(builder.Sources.Count).Min();
        builder.Sources.Insert(insertIndex, source);
        return builder;
    }

    private static bool IsApplicationEnvironmentVariablesSource(IConfigurationSource source)
    {
        if (source.GetType().Name != "EnvironmentVariablesConfigurationSource")
            return false;

        var prefix = source.GetType().GetProperty("Prefix")?.GetValue(source) as string;
        return string.IsNullOrEmpty(prefix);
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
