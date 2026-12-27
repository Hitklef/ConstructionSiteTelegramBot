using IBK.Bots.Core.Abstractions.Configuration;

namespace IBK.Bots.Core.Configuration;

/// <summary>
/// The one shape of every configuration failure message (plan/03 §4): the exact key, what is wrong, and where to put the
/// value — the Local settings file for the environment or the environment variable spelling — so that a failed start is
/// fixed without reading code.
/// </summary>
internal static class ConfigurationFailure
{
    public static string Missing(string key, string what) =>
        $"{key} is empty — put {what} into appsettings.{{Environment}}.Local.json or {ConfigurationSections.ToEnvironmentVariable(key)}.";

    public static string Invalid(string key, string what) =>
        $"{key} is invalid — {what} (appsettings*.json or {ConfigurationSections.ToEnvironmentVariable(key)}).";
}
