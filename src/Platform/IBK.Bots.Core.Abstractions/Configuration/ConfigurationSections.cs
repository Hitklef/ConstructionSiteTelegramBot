namespace IBK.Bots.Core.Abstractions.Configuration;

/// <summary>Top-level configuration section names (ARCHITECTURE §4, plan/03 §4). Runtime limits are not here: they live in <c>core.settings</c>.</summary>
public static class ConfigurationSections
{
    public const string Storage = "Storage";
    public const string Database = "Database";
    public const string Backup = "Backup";
    public const string Bots = "Bots";
    public const string BotsDefaults = "Bots:Defaults";
    public const string BotsInstances = "Bots:Instances";
    public const string Modules = "Modules";
    public const string Ai = "Ai";
    public const string Drive = "Drive";
    public const string Seed = "Seed";
    public const string Logging = "Logging";
    public const string MiniApp = "MiniApp";

    /// <summary>The section of one module: <c>Modules:&lt;Code&gt;</c> (the code as written in configuration, e.g. <c>Expenses</c>).</summary>
    public static string Module(string code) => $"{Modules}:{code}";

    /// <summary>The section of one bot instance: <c>Bots:Instances:&lt;name&gt;</c>.</summary>
    public static string BotInstance(string name) => $"{BotsInstances}:{name}";

    /// <summary>Environment-variable spelling of a configuration key (<c>Section__Key</c>), as used by compose and <c>.env</c>.</summary>
    public static string ToEnvironmentVariable(string key) => key.Replace(":", "__", StringComparison.Ordinal);
}
