using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;

namespace IBK.Bots.Core.MiniApp;

/// <summary>
/// The landing page: what this person may open, and nothing else. It is what the bot's menu button leads to, so it is
/// also the answer to "what is this app" for somebody who has never pressed a button inside a message.
/// <para>
/// It lists only the pages that mean something without an id (<see cref="IMiniAppPageProvider.OnHome"/>), which is
/// why a report table is not on it: a table of nothing is not a page, it is an error with a heading.
/// </para>
/// </summary>
internal sealed class HomePage : IMiniAppPageProvider
{
    private readonly Lazy<MiniAppCatalog> _catalog;
    private readonly ITexts _texts;

    /// <summary>
    /// The catalogue is taken lazily because this page is one of the pages it is built from: a screen that lists what
    /// the others are is always inside the list. It is the fourth time this shape has come up — parts 13, 15 and 17
    /// each closed the same kind of circle — and the answer is the same, because nothing asks for the list while the
    /// container is still being built.
    /// </summary>
    public HomePage(Lazy<MiniAppCatalog> catalog, ITexts texts)
    {
        _catalog = catalog;
        _texts = texts;
    }

    public string Route => MiniAppRoutes.Home;

    public string ModuleCode => ModuleCodes.Core;

    public string TitleKey => "app.home.title";

    public IReadOnlyList<string> AllowedRoles => [];

    /// <summary>It is the home screen; it does not list itself.</summary>
    public bool OnHome => false;

    public Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string language = context.Language;
        List<MiniAppLink> links =
        [
            .. _catalog.Value.For(context.Person)
                .Where(static page => page.OnHome)
                .Select(page => new MiniAppLink(page.Route, _texts.Resolve(page.TitleKey, language))),
        ];

        return Task.FromResult(new MiniAppPage(_texts.Resolve("app.home.title", language))
        {
            Lead = _texts.Resolve("app.home.lead", language, context.Person.FullName),
            Links = [.. links, MiniAppLink.Close(_texts.Resolve("app.back.chat", language))],
            Empty = links.Count == 0 ? _texts.Resolve("app.home.nothing", language) : null,
        });
    }
}
