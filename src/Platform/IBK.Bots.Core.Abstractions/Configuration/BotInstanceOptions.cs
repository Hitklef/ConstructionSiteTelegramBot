namespace IBK.Bots.Core.Abstractions.Configuration;

/// <summary>
/// One Telegram bot as seen by the platform (AGENT_GUIDE §3: a bot = token + configured list of modules).
/// Resolved per instance name as <c>Bots:Defaults</c> overlaid by <c>Bots:Instances:&lt;name&gt;</c> and registered as named options;
/// <see cref="Modules"/> selects which registered modules the bot exposes (the registry arrives in part 09).
/// </summary>
public sealed class BotInstanceOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>BotFather token.</summary>
    [Secret]
    public string Token { get; set; } = string.Empty;

    /// <summary>Module codes (lower case: <c>expenses</c>, <c>staffing</c>, <c>materials</c>, <c>office</c>, <c>admin</c>).</summary>
    public List<string> Modules { get; set; } = [];

    public PollingOptions Polling { get; set; } = new();

    /// <summary>The monitoring group of this bot (part 06): where its incidents and digests go.</summary>
    public long MonitoringChatId { get; set; }

    /// <summary>
    /// The value to configure before the group exists (deploy/runbook.md §1.2): the id is required to start, and it
    /// is learned from the running bot with <c>/chatid</c>. With this value the Host starts, sends nothing to the
    /// group, skips the group invitation for a new administrator and says so in the startup summary. A real chat id
    /// is never −1.
    /// </summary>
    public const long MonitoringChatIdNotYet = -1;

    /// <summary>Whether a monitoring group is actually configured: neither empty nor the placeholder.</summary>
    public bool HasMonitoringChat => MonitoringChatId != 0 && MonitoringChatId != MonitoringChatIdNotYet;
}

/// <summary>Long-polling parameters (plan/07 §4); runtime limits such as handler counts are settings, not configuration.</summary>
public sealed class PollingOptions
{
    public int TimeoutSeconds { get; set; } = 30;

    public int Limit { get; set; } = 100;

    /// <summary>Pause after a failed poll before the next attempt.</summary>
    public int RetryDelaySeconds { get; set; } = 5;

    /// <summary>Skip the updates that arrived while the bot was down (plan/07: false in Production).</summary>
    public bool DropPendingUpdatesOnStart { get; set; }
}
