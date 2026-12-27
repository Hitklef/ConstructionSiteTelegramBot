namespace IBK.Bots.Core.Abstractions.Localization;

/// <summary>
/// Every word a person reads comes from here (AGENT_GUIDE §2: user-facing texts are resource keys, never literals in
/// code). Ukrainian is the neutral culture, English and Russian are translations; a key with no translation falls back
/// to Ukrainian rather than showing the key. Part 08 adds the conversation's own keys and the formatters; part 06
/// needs it for the event catalogue.
/// </summary>
public interface ITexts
{
    /// <summary>
    /// The text of a key in the given language, with <c>{0}</c>-style arguments filled in. Named like
    /// <c>ISettings.Resolve</c> because it does the same thing: walk a fallback chain until the key has a value.
    /// </summary>
    string Resolve(string key, string language, params object?[] arguments);

    /// <summary>Whether the key exists in that language's own resources (the catalogue test asks this).</summary>
    bool Has(string key, string language);
}
