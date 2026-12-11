using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Company.Service.Infrastructure.Configuration;

public static class StartupOptionsBinding
{
    /// <summary>Binds a section snapshot; changes take effect after a process restart.</summary>
    public static OptionsBuilder<TOptions> BindAtStartup<TOptions>(this OptionsBuilder<TOptions> builder,
        IConfigurationSection section, Action<BinderOptions>? configureBinder = null)
        where TOptions : class
    {
        var entries = section.AsEnumerable().ToArray();
        var snapshot = new ConfigurationBuilder().AddInMemoryCollection(entries).Build().GetSection(section.Path);
        var paths = entries.Select(entry => entry.Key).OrderByDescending(key => key.Length).ToArray();
        return builder.Configure(options =>
        {
            try
            {
                snapshot.Bind(options, configureBinder);
            }
            catch (InvalidOperationException error)
            {
                // A conversion exception may include a configured value. Report only known paths, never the
                // original exception or its data. Binder versions without key diagnostics fall back to the section.
                var path = FindBindingPath(error, paths) ?? section.Path;
                throw new InvalidOperationException($"Configuration '{path}' contains an invalid key or value.");
            }
        });
    }

    private static string? FindBindingPath(Exception error, string[] paths)
    {
        for (Exception? current = error; current is not null; current = current.InnerException)
        {
            if (paths.FirstOrDefault(path => current.Message.Contains($"'{path}'", StringComparison.OrdinalIgnoreCase))
                is { } path)
                return path;
        }

        return null;
    }
}
