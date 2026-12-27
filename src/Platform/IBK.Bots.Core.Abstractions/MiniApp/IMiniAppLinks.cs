namespace IBK.Bots.Core.Abstractions.MiniApp;

/// <summary>
/// The one place a link into the Mini App is built. Everything that wants to offer a way in asks here and is given
/// either a URL or nothing, and the nothing is the ordinary case until the owner has a domain (plan/20 §1). A caller
/// that checks for null is a caller that behaves correctly on a deployment with no Mini App, which is every
/// deployment today — so the check is not defensive, it is the normal path.
/// </summary>
public interface IMiniAppLinks
{
    /// <summary>Whether there is an address to open. False means every <c>Page</c> call returns null.</summary>
    bool IsPublished { get; }

    /// <summary>
    /// The full URL of a page, or <see langword="null"/> when the app is not published. The route is one of
    /// <see cref="MiniAppRoutes"/>, with its query already on it.
    /// </summary>
    string? Page(string route);

    /// <summary>
    /// A button that opens a page, or <see langword="null"/> when the app is not published — so a step can write
    /// <c>links.Button(caption, route) is { } button</c> and add nothing at all when there is nothing to add.
    /// </summary>
    Conversation.ScreenButton? Button(string caption, string route);

    /// <summary>
    /// A bottom-keyboard button that opens a page, or <see langword="null"/> when the app is not published. A page
    /// opened this way may answer into the chat (<c>sendData</c>) — which is how a form of plan/20 comes back as
    /// <see cref="Conversation.StepInput.WebAppData"/>. <paramref name="action"/> is what the step calls it; it is
    /// never received, because the caption never comes back, but it keeps the option a proper one.
    /// </summary>
    Conversation.ScreenOption? KeyboardButton(string action, string caption, string route, string? key = null);
}

/// <summary>
/// The routes of the app, named once. A route is written here rather than spelled at each end, because a link and the
/// page it opens are two halves of one decision and they belong in one file.
/// <para>
/// Release 1 reads and does not write (plan/20 §1). The three pages that change something — the draft form, the
/// resource picker and the office decision — are not here, because a constant naming a page that does not exist is a
/// lie the compiler cannot catch.
/// </para>
/// </summary>
public static class MiniAppRoutes
{
    /// <summary>The landing page: whatever this person may open.</summary>
    public const string Home = "";

    /// <summary>A report run as a table (plan/19 §4's <c>🗂 Таблиця</c>, drawn by this part).</summary>
    public const string Report = "reports";

    /// <summary>An object's requests and what has arrived against them.</summary>
    public const string Requests = "requests";

    /// <summary>«📊 Звіти»: every report page a person may open (<c>IMiniAppPageProvider.OnReports</c>), by name.</summary>
    public const string ReportsList = "reports/list";

    /// <summary>
    /// Where the shell serves a page that is a file (<c>MiniAppPage.File</c>): <c>/app/files/&lt;route&gt;</c>, let in by
    /// the bot's ticket in the query, because the download is made by Telegram's client and not by the page.
    /// </summary>
    public const string FilesPrefix = "files";

    /// <summary>A route with one query value on it: <c>reports?run=41</c>.</summary>
    public static string With(string route, string name, long value) =>
        $"{route}?{name}={value.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
}
