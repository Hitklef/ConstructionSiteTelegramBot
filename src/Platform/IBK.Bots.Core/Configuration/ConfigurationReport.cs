using IBK.Bots.Core.Abstractions.Configuration;
using Microsoft.Extensions.Configuration;

namespace IBK.Bots.Core.Configuration;

/// <summary>
/// The effective configuration as one line per key, secrets masked (plan/03 §5: printed by <c>--check-startup</c>).
/// Only the platform sections are listed, never the whole configuration root (that would include the process environment).
/// </summary>
public static class ConfigurationReport
{
    private static readonly string[] Sections =
    [
        ConfigurationSections.Storage,
        ConfigurationSections.Database,
        ConfigurationSections.Backup,
        ConfigurationSections.Bots,
        ConfigurationSections.Modules,
        ConfigurationSections.Ai,
        ConfigurationSections.Drive,
        ConfigurationSections.Seed,
        ConfigurationSections.Logging,
    ];

    /// <param name="configuration">The configuration root.</param>
    /// <param name="additionalSecretKeys">Secret keys of modules, in the same shape as <see cref="ConfigurationSecrets.PlatformKeys"/>.</param>
    public static IReadOnlyList<string> Render(IConfiguration configuration, IEnumerable<string>? additionalSecretKeys = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        string[] extra = additionalSecretKeys is null ? [] : [.. additionalSecretKeys];
        List<string> lines = [];
        foreach (string section in Sections)
        {
            foreach (KeyValuePair<string, string?> pair in configuration.GetSection(section).AsEnumerable()
                .Where(static pair => pair.Value is not null)
                .OrderBy(static pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            {
                string value = ConfigurationSecrets.IsSecret(pair.Key, extra)
                    ? (string.IsNullOrEmpty(pair.Value) ? "(empty)" : "***")
                    : (pair.Value!.Length == 0 ? "(empty)" : pair.Value);
                lines.Add($"{pair.Key} = {value}");
            }
        }

        return lines;
    }
}
