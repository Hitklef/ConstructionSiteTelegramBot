namespace IBK.Bots.Core.Abstractions.Configuration;

/// <summary>The bot instances found under <c>Bots:Instances</c>; each is available as named <c>IOptionsMonitor&lt;BotInstanceOptions&gt;</c>.</summary>
public interface IBotInstanceCatalog
{
    /// <summary>Instance names in configuration order.</summary>
    IReadOnlyList<string> Names { get; }

    /// <summary>The resolved options of one instance (defaults overlaid by the instance section).</summary>
    BotInstanceOptions Resolve(string name);
}
