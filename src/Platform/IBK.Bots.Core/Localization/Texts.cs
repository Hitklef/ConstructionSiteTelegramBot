using System.Collections.Concurrent;
using System.Globalization;
using System.Resources;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Localization;

/// <summary>
/// The platform's texts, from <c>.resx</c> compiled into the assemblies (plan/08 §5; part 06 is the first user).
/// Ukrainian is the neutral culture, so a key that has no translation still reads as a sentence instead of a key.
/// Modules register their own resources under their prefix, which is how a module's texts stay in the module.
/// Lookups are a dictionary hit after the first one per (key, language).
/// </summary>
public sealed class Texts : ITexts
{
    private readonly List<TextSource> _sources = [];
    private readonly ConcurrentDictionary<(string Key, string Language), string?> _cache = new();
    private readonly ConcurrentDictionary<string, byte> _missing = new(StringComparer.Ordinal);

    public Texts(ResourceManager coreResources)
    {
        ArgumentNullException.ThrowIfNull(coreResources);
        Register(string.Empty, coreResources);
    }

    /// <summary>
    /// Called the first time a key is asked for that no resource file defines in any language. By then the person
    /// has already been shown the key itself — <see cref="Resolve"/> never throws, because a missing sentence is a
    /// bug and a conversation that crashes over it is a worse one — so this is how the bug gets noticed: the Host
    /// writes a warning, and the test harness fails the test. Part 21's review found 25 keys that had never been
    /// written and that no test had missed, because the key on the screen and the key in the assertion matched.
    /// </summary>
    public Action<string>? Missing { get; set; }

    /// <summary>Every key that was asked for and found nowhere since this instance was created, in order.</summary>
    public IReadOnlyList<string> MissingKeys => [.. _missing.Keys.Order(StringComparer.Ordinal)];

    /// <summary>The platform's own texts.</summary>
    public static Texts CreateDefault() => new(CoreTexts.Resources);

    /// <summary>Adds a module's resources; <paramref name="prefix"/> is the first segment of its keys (<c>expenses</c>).</summary>
    public void Register(string prefix, ResourceManager resources)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentNullException.ThrowIfNull(resources);

        lock (_sources)
        {
            _sources.Add(new TextSource(prefix, resources));
            _cache.Clear();
        }
    }

    public string Resolve(string key, string language, params object?[] arguments)
    {
        ArgumentNullException.ThrowIfNull(key);

        string? found = Lookup(key, language) ?? Lookup(key, Languages.Default);
        if (found is null && _missing.TryAdd(key, 0))
        {
            Missing?.Invoke(key);
        }

        // A missing key is a bug in the code, not something to hide from the person who hit it.
        string text = found ?? key;
        return arguments is { Length: > 0 } ? string.Format(CultureInfo.InvariantCulture, text, arguments) : text;
    }

    public bool Has(string key, string language) => Lookup(key, language) is not null;

    private string? Lookup(string key, string language) =>
        _cache.GetOrAdd((key, language), static (lookup, self) => self.Read(lookup.Key, lookup.Language), this);

    private string? Read(string key, string language)
    {
        CultureInfo culture = CultureOf(language);
        lock (_sources)
        {
            // The most specific prefix wins, so a module may override a platform text for its own screens.
            foreach (TextSource source in _sources.OrderByDescending(static source => source.Prefix.Length))
            {
                if (!source.Covers(key))
                {
                    continue;
                }

                if (Read(source.Resources, key, culture) is { } text)
                {
                    return text;
                }
            }
        }

        return null;
    }

    /// <summary>Reads the key from that language alone — never from the neutral fallback, which <see cref="Has"/> must not see.</summary>
    private static string? Read(ResourceManager resources, string key, CultureInfo culture)
    {
        try
        {
            ResourceSet? set = resources.GetResourceSet(culture, createIfNotExists: true, tryParents: false);
            return set?.GetString(key);
        }
        catch (MissingManifestResourceException)
        {
            return null;
        }
    }

    private static CultureInfo CultureOf(string language) =>
        language == Languages.Default ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo(language);

    private sealed record TextSource(string Prefix, ResourceManager Resources)
    {
        public bool Covers(string key) =>
            Prefix.Length == 0 || key.StartsWith(Prefix, StringComparison.Ordinal);
    }
}

/// <summary>The platform's resource file (<c>CoreTexts.resx</c> and its translations).</summary>
public static class CoreTexts
{
    public static ResourceManager Resources { get; } =
        new("IBK.Bots.Core.Localization.CoreTexts", typeof(CoreTexts).Assembly);
}

/// <summary>What the Host writes when <see cref="Texts.Missing"/> fires; a warning, so the monitoring group sees it.</summary>
public static partial class TextsLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Text key {TextKey} has no translation in any resource file; the person was shown the key itself")]
    public static partial void Missing(ILogger logger, string textKey);
}
