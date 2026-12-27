using System.Globalization;
using IBK.Bots.Core.Abstractions.MasterData;

namespace IBK.Bots.Core.Abstractions.MiniApp;

/// <summary>
/// Everything a page is given: who is reading it, in what language, and what the address asked for. It is the web's
/// shape stopped at the door — a provider never sees a request, a header or a connection, so a module cannot come to
/// depend on the Mini App being HTTP, and a page can be rendered in a test by handing it a person and two values.
/// </summary>
/// <param name="Person">Resolved from the init data Telegram signed; never null, never unknown.</param>
/// <param name="Language">The person's, as everywhere else in the platform.</param>
/// <param name="Query">What the address carried.</param>
public sealed record MiniAppContext(UserInfo Person, string Language, MiniAppQuery Query)
{
    /// <summary>
    /// The bot instance whose signature let the person in — the one whose chat opened the page, which is where a
    /// form's prefill is read from (<see cref="Conversation.IDraftAdministration.FindAsync"/>). Empty in a test that
    /// renders a page by hand.
    /// </summary>
    public string Bot { get; init; } = string.Empty;
}

/// <summary>
/// The query string, read as values rather than as text. Every accessor returns null rather than throwing, and a
/// value that is not a number is a missing number — a page reached with a hand-edited address gets the same answer as
/// a page reached with none, which is the only answer that does not need a page to defend itself.
/// </summary>
public sealed class MiniAppQuery
{
    private readonly IReadOnlyDictionary<string, string> _values;

    public MiniAppQuery(IReadOnlyDictionary<string, string> values) => _values = values;

    public static MiniAppQuery Empty { get; } = new(new Dictionary<string, string>(StringComparer.Ordinal));

    public string? Text(string name) =>
        _values.TryGetValue(name, out string? value) && value.Length > 0 ? value : null;

    public long? Number(string name) =>
        long.TryParse(Text(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) ? value : null;

    /// <summary>The 1-based page asked for; anything that is not a page number is the first one.</summary>
    public int Page(string name = "page")
    {
        long? value = Number(name);
        return value is > 0 and <= int.MaxValue ? (int)value.Value : 1;
    }

    public bool Flag(string name) => Text(name) is "1" or "true";
}
