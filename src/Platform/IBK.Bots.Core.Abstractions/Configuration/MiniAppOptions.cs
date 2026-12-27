namespace IBK.Bots.Core.Abstractions.Configuration;

/// <summary>
/// <c>MiniApp</c>: the Telegram Mini App of part 20. Every value has a default that means "not published yet", because
/// the one thing the app cannot be given by this repository is the address it lives at — Telegram will not open a Mini
/// App without an HTTPS URL, and the domain and its DNS record are the owner's (plan/20 §1, plan/21).
/// <para>
/// With <see cref="BaseUrl"/> empty the pages are built, registered and served on the internal port exactly as they
/// are when it is set; what is missing is every way in. No <c>web_app</c> button is drawn, and the bot's menu button
/// stays Telegram's default. That is deliberate: a button that opened nothing would be worse than no button, and it
/// means the part can ship, and be deployed, before the domain exists.
/// </para>
/// </summary>
public sealed class MiniAppOptions
{
    public const string SectionName = ConfigurationSections.MiniApp;

    /// <summary>
    /// Where the app is published, without a trailing slash: <c>https://bots.example.com</c>. Empty means unpublished.
    /// Telegram requires HTTPS, so anything else is refused at start rather than at the first button.
    /// </summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>How long a signed <c>initData</c> is accepted for; Telegram's own guidance is a day.</summary>
    public int InitDataMaxAgeHours { get; set; } = 24;

    /// <summary>Requests per minute per person, across every page (SECURITY §5).</summary>
    public int RequestsPerMinutePerUser { get; set; } = 60;

    /// <summary>Requests per minute per address, which is what a person behind a shared network shares (SECURITY §5).</summary>
    public int RequestsPerMinutePerAddress { get; set; } = 600;

    /// <summary>Rows on one page of a table; a phone scrolls, but not forever.</summary>
    public int PageSize { get; set; } = 100;

    /// <summary>Whether the app is served at all. Off is for a deployment that wants the bot and nothing public.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Whether there is somewhere to send people; everything that draws a way in asks this and nothing else.</summary>
    public bool IsPublished => Enabled && BaseUrl.Length > 0;
}
