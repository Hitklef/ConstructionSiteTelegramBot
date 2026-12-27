using System.Reflection;
using IBK.Bots.Core.Abstractions.Configuration;

namespace IBK.Bots.Core.Configuration;

/// <summary>
/// The secret keys of the configuration model, discovered from <see cref="SecretAttribute"/> on the options classes.
/// Used by the templates test (every key must appear in <c>.env.example</c> and <c>appsettings.Local.example.json</c>)
/// and by <see cref="ConfigurationReport"/> to mask values. Bot instance keys carry the placeholder segment
/// <see cref="InstancePlaceholder"/>.
/// </summary>
public static class ConfigurationSecrets
{
    public const string InstancePlaceholder = "<name>";

    private static readonly string[] SecretLikeSuffixes = ["Token", "Password", "Secret", "PrivateKey", "ApiKey", "ConnectionString"];

    /// <summary>Secret keys of the platform sections, e.g. <c>Bots:Instances:&lt;name&gt;:Token</c>, <c>Database:App</c>.</summary>
    public static IReadOnlyList<string> PlatformKeys { get; } = Discover();

    /// <summary>
    /// True when the value of <paramref name="key"/> must never be printed: a known secret key (platform or
    /// <paramref name="additionalSecretKeys"/>) or a key whose last segment looks like one (Token, Password, Key…).
    /// </summary>
    public static bool IsSecret(string key, IEnumerable<string>? additionalSecretKeys = null)
    {
        ArgumentNullException.ThrowIfNull(key);

        string normalized = Normalize(key);
        if (PlatformKeys.Contains(normalized, StringComparer.OrdinalIgnoreCase)
            || (additionalSecretKeys?.Contains(normalized, StringComparer.OrdinalIgnoreCase) ?? false))
        {
            return true;
        }

        string last = key[(key.LastIndexOf(':') + 1)..];
        return last.Equals("Key", StringComparison.OrdinalIgnoreCase)
            || SecretLikeSuffixes.Any(suffix => last.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Replaces the instance name in <c>Bots:Instances:&lt;name&gt;:…</c> with the placeholder so keys compare by shape.</summary>
    public static string Normalize(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        const string prefix = ConfigurationSections.BotsInstances + ":";
        if (!key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return key;
        }

        int nameEnd = key.IndexOf(':', prefix.Length);
        return nameEnd < 0 ? key : $"{prefix}{InstancePlaceholder}{key[nameEnd..]}";
    }

    private static string[] Discover()
    {
        List<string> keys = [];
        Collect(typeof(StorageOptions), StorageOptions.SectionName, keys);
        Collect(typeof(DatabaseOptions), DatabaseOptions.SectionName, keys);
        Collect(typeof(BackupOptions), BackupOptions.SectionName, keys);
        Collect(typeof(AiOptions), AiOptions.SectionName, keys);
        Collect(typeof(DriveOptions), DriveOptions.SectionName, keys);
        Collect(typeof(SeedOptions), SeedOptions.SectionName, keys);
        Collect(typeof(BotInstanceOptions), ConfigurationSections.BotInstance(InstancePlaceholder), keys);
        return [.. keys];
    }

    private static void Collect(Type type, string prefix, List<string> keys)
    {
        foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(static p => p.CanWrite))
        {
            string key = $"{prefix}:{property.Name}";
            if (property.GetCustomAttribute<SecretAttribute>() is not null)
            {
                keys.Add(key);
            }
            else if (property.PropertyType.Namespace == typeof(SecretAttribute).Namespace && property.PropertyType.IsClass)
            {
                Collect(property.PropertyType, key, keys);
            }
        }
    }
}
