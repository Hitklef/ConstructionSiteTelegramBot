using IBK.Bots.Core.Abstractions.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace IBK.Bots.Core.Configuration;

/// <summary>
/// Named <see cref="BotInstanceOptions"/>: <c>Bots:Defaults</c> overlaid by <c>Bots:Instances:&lt;name&gt;</c>
/// (plan/03 §4, see <see cref="BotInstances.Resolve"/>). The unnamed instance is never a bot and stays empty.
/// </summary>
internal sealed class BotInstanceOptionsSetup(IConfiguration configuration) : IConfigureNamedOptions<BotInstanceOptions>
{
    public void Configure(string? name, BotInstanceOptions options)
    {
        if (string.IsNullOrEmpty(name))
        {
            return;
        }

        BotInstanceOptions resolved = BotInstances.Resolve(configuration, name);
        options.Enabled = resolved.Enabled;
        options.Token = resolved.Token;
        options.Modules = resolved.Modules;
        options.Polling = resolved.Polling;
        options.MonitoringChatId = resolved.MonitoringChatId;
    }

    public void Configure(BotInstanceOptions options) => Configure(Options.DefaultName, options);
}
