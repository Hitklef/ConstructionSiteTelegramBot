namespace IBK.Bots.Core.Abstractions.Configuration;

/// <summary>
/// <c>Ai</c>: one AI runtime for every module (AGENT_GUIDE §3 "AI is one module"): the Claude Code CLI inside the container,
/// authorised by the login kept in <see cref="ConfigDirectory"/> (the <c>/claude</c> volume) or by <see cref="OAuthToken"/>
/// (<c>claude setup-token</c>). <c>IBK.Bots.Ai</c> (part 11) is built on these values; an empty <see cref="ExecutablePath"/>
/// switches AI off, and every module then hears <c>ai.disabled</c> and falls back to the office entering the data.
/// </summary>
public sealed class AiOptions
{
    public const string SectionName = ConfigurationSections.Ai;

    /// <summary>The CLI; empty = AI disabled, honestly, everywhere.</summary>
    public string ExecutablePath { get; set; } = "claude";

    /// <summary><c>CLAUDE_CONFIG_DIR</c>: where the login lives; empty = the CLI default.</summary>
    public string ConfigDirectory { get; set; } = string.Empty;

    /// <summary>Working directory of the CLI process; empty = the process's current directory.</summary>
    public string WorkingDirectory { get; set; } = string.Empty;

    /// <summary>Model alias or full name (sonnet | haiku | opus | claude-…).</summary>
    public string Model { get; set; } = "sonnet";

    public int TimeoutSeconds { get; set; } = 180;

    /// <summary>Agentic turns allowed per task; every task is prompt → JSON, so a small number.</summary>
    public int MaxTurns { get; set; } = 3;

    /// <summary><c>--permission-mode</c>; the tool set is restricted to Read anyway.</summary>
    public string PermissionMode { get; set; } = "bypassPermissions";

    /// <summary>Long-lived token from <c>claude setup-token</c>; alternative to the login on the volume.</summary>
    [Secret]
    public string OAuthToken { get; set; } = string.Empty;

    /// <summary>The vision pipeline's tools (<c>Ai:Vision</c>).</summary>
    public VisionOptions Vision { get; set; } = new();

    /// <summary>Whether a runtime is configured at all.</summary>
    public bool Enabled => !string.IsNullOrWhiteSpace(ExecutablePath);
}
