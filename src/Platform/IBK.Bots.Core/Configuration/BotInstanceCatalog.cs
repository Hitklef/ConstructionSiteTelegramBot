using IBK.Bots.Core.Abstractions.Configuration;
using Microsoft.Extensions.Options;

namespace IBK.Bots.Core.Configuration;

internal sealed class BotInstanceCatalog(IReadOnlyList<string> names, IOptionsMonitor<BotInstanceOptions> options) : IBotInstanceCatalog
{
    public IReadOnlyList<string> Names => names;

    public BotInstanceOptions Resolve(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return names.Contains(name, StringComparer.Ordinal)
            ? options.Get(name)
            : throw new KeyNotFoundException($"Bot instance \"{name}\" is not configured under {ConfigurationSections.BotsInstances} (known: {string.Join(", ", names)}).");
    }
}
