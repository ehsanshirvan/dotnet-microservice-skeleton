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
        var snapshot = new ConfigurationBuilder().AddInMemoryCollection(section.AsEnumerable()).Build()
            .GetSection(section.Path);
        return builder.Configure(options => snapshot.Bind(options, configureBinder));
    }
}
