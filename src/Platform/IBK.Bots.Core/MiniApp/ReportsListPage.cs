using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;

namespace IBK.Bots.Core.MiniApp;

/// <summary>
/// «📊 Звіти» (owner, 2026-10-15): one page that lists every report page a person may open, by name — the modules'
/// own pages, flagged <see cref="IMiniAppPageProvider.OnReports"/>. It is the home page's idea applied to one kind of
/// page: the platform knows the list and nothing about any report on it, so a module adds a report by adding a page.
/// The estimator's menu opens this page; the report itself asks its own questions (an object) on its own page.
/// </summary>
internal sealed class ReportsListPage : IMiniAppPageProvider
{
    private readonly Lazy<MiniAppCatalog> _catalog;
    private readonly ITexts _texts;

    public ReportsListPage(Lazy<MiniAppCatalog> catalog, ITexts texts)
    {
        _catalog = catalog;
        _texts = texts;
    }

    public string Route => MiniAppRoutes.ReportsList;

    public string ModuleCode => ModuleCodes.Core;

    public string TitleKey => "app.reports.title";

    /// <summary>Empty: who sees which report is each report's business; a person with none sees an empty list.</summary>
    public IReadOnlyList<string> AllowedRoles => [];

    public Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string language = context.Language;
        List<MiniAppLink> reports =
        [
            .. _catalog.Value.For(context.Person)
                .Where(static page => page.OnReports)
                .Select(page => new MiniAppLink(page.Route, _texts.Resolve(page.TitleKey, language))),
        ];

        return Task.FromResult(new MiniAppPage(_texts.Resolve("app.reports.title", language))
        {
            Lead = reports.Count == 0 ? null : _texts.Resolve("app.reports.lead", language),
            Links = [.. reports, MiniAppLink.Close(_texts.Resolve("app.back.chat", language))],
            Empty = reports.Count == 0 ? _texts.Resolve("app.reports.nothing", language) : null,
        });
    }
}
