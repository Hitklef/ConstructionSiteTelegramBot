using IBK.Bots.Core.Abstractions.Configuration;
using Microsoft.Extensions.Configuration;

namespace IBK.Bots.Core.Configuration;

/// <summary>
/// Reads bot instances straight from configuration — for the composition root, which decides what to register
/// before the service provider exists. At runtime use <see cref="IBotInstanceCatalog"/> / named <c>IOptionsMonitor</c>.
/// </summary>
public static class BotInstances
{
    /// <summary>Instance names in configuration order — the keys under <c>Bots:Instances</c>.</summary>
    public static IReadOnlyList<string> Names(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return [.. configuration.GetSection(ConfigurationSections.BotsInstances).GetChildren().Select(static child => child.Key)];
    }

    /// <summary><c>Bots:Defaults</c> overlaid by <c>Bots:Instances:&lt;name&gt;</c>; lists replaced, not concatenated.</summary>
    public static BotInstanceOptions Resolve(IConfiguration configuration, string name)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        BotInstanceOptions options = new();
        IConfigurationSection defaults = configuration.GetSection(ConfigurationSections.BotsDefaults);
        IConfigurationSection instance = configuration.GetSection(ConfigurationSections.BotInstance(name));

        defaults.Bind(options);
        if (instance.GetSection(nameof(BotInstanceOptions.Modules)).Exists())
        {
            options.Modules.Clear();
        }

        instance.Bind(options);
        return options;
    }
}
