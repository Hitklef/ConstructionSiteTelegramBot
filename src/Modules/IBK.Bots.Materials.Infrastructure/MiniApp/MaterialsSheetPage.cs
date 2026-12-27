using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Localization;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Infrastructure.Operations;

namespace IBK.Bots.Materials.Infrastructure.MiniApp;

/// <summary>
/// «📖 Відомість об'єкта» under «📊 Звіти» (owner, 2026-10-16: «переглянути, які матеріали є і які у них номери»): the
/// positions of the object's current resource sheet as the estimator uploaded them — number, name, unit, and since
/// plan/15 §14 their state (struck off, run out) — and nothing of their movement, which is the materials report's.
/// The object is asked the way the report asks it, through the report page's own picker, so the two pages offer the
/// same objects to the same person. Opened from the «📖 Відомість» step with <c>edit=1</c>, every row leads to its
/// form and the page offers a new position; from the reports it is the same table, read-only, because a form answers
/// into the chat and only that step is listening.
/// </summary>
internal sealed class MaterialsSheetPage : IMiniAppPageProvider
{
    public const string PageRoute = "materials/sheet";

    private readonly IResourceStore _resources;
    private readonly MaterialsReportPage _report;
    private readonly ITexts _texts;

    public MaterialsSheetPage(IResourceStore resources, MaterialsReportPage report, ITexts texts)
    {
        _resources = resources;
        _report = report;
        _texts = texts;
    }

    public string Route => PageRoute;

    public string ModuleCode => ModuleCodes.Materials;

    public string TitleKey => "materials.app.sheet.title";

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Office, RoleCodes.Admin];

    public bool OnHome => false;

    public bool OnReports => true;

    public async Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string language = context.Language;
        string title = _texts.Resolve(TitleKey, language);
        MiniAppLink back = new(MiniAppRoutes.ReportsList, _texts.Resolve("materials.app.report.back", language));

        if (_report.Site(context) is not { } site)
        {
            IReadOnlyList<ObjectInfo> sites = _report.Sites(context.Person);
            if (sites.Count == 1)
            {
                return await SheetAsync(sites[0], title, back, language, context.Query.Flag(SheetForms.EditQuery), cancellationToken).ConfigureAwait(false);
            }

            return new MiniAppPage(title)
            {
                Lead = sites.Count == 0 ? null : _texts.Resolve("materials.app.report.pick", language),
                Empty = sites.Count == 0 ? _texts.Resolve("materials.app.report.none", language) : null,
                Links =
                [
                    .. sites.Select(item => new MiniAppLink(MiniAppRoutes.With(PageRoute, "object", item.Id), item.Name)),
                    back,
                    MiniAppLink.Close(_texts.Resolve("app.back.chat", language)),
                ],
            };
        }

        return await SheetAsync(site, title, back, language, context.Query.Flag(SheetForms.EditQuery), cancellationToken).ConfigureAwait(false);
    }

    private async Task<MiniAppPage> SheetAsync(ObjectInfo site, string title, MiniAppLink back, string language, bool editing, CancellationToken cancellationToken)
    {
        IReadOnlyList<MiniAppLink> links = editing
            ? [new MiniAppLink(SheetForms.AddFormRoute(site.Id), _texts.Resolve("materials.app.sheet.add", language)), MiniAppLink.Close(_texts.Resolve("app.back.chat", language))]
            : [back, MiniAppLink.Close(_texts.Resolve("app.back.chat", language))];
        ResourceVersion? version = await _resources.CurrentAsync(site.Id, cancellationToken).ConfigureAwait(false);
        if (version is null)
        {
            return new MiniAppPage(title)
            {
                Lead = site.Name,
                Empty = _texts.Resolve("materials.app.sheet.empty", language, site.Name),
                Links = links,
            };
        }

        // The struck-off positions are shown with the rest: the report keeps them, and the estimator may put one back.
        IReadOnlyList<ResourceItem> positions = await _resources.PositionsAsync(site.Id, includeRemoved: true, cancellationToken).ConfigureAwait(false);
        return new MiniAppPage(title)
        {
            Lead = _texts.Resolve(
                "materials.app.sheet.lead",
                language,
                site.Name,
                version.VersionNo,
                Formats.FullDay(DateOnly.FromDateTime(Formats.Local(version.LoadedAt).DateTime)),
                positions.Count(static item => !item.IsRemoved)),
            Table = new MiniAppTable(
                [
                    new ReportColumn("pos_no", _texts.Resolve("materials.app.sheet.pos", language), ReportColumnFormats.Text),
                    new ReportColumn("name", _texts.Resolve("materials.app.sheet.name", language), ReportColumnFormats.Text),
                    new ReportColumn("unit", _texts.Resolve("materials.app.sheet.unit", language), ReportColumnFormats.Text),
                    new ReportColumn("state", _texts.Resolve("materials.app.sheet.state", language), ReportColumnFormats.Text),
                ],
                [.. positions.Select(item => Row(item, language))])
            {
                RowRoutes = editing ? [.. positions.Select(item => (string?)SheetForms.PositionFormRoute(site.Id, item.Id))] : [],
            },
            Empty = _texts.Resolve("materials.app.report.nothing", language),
            Links = links,
            Notes = editing ? [_texts.Resolve("materials.app.sheet.edit.note", language)] : [],
        };
    }

    /// <summary>One position as the table draws it; the state cell is empty for a position that is simply there.</summary>
    private IReadOnlyList<ReportCell> Row(ResourceItem item, string language)
    {
        string state = State(_texts, item, language);
        return [new(item.PosNo, item.PosNo), new(item.Name, item.Name), new(item.Unit, item.Unit), new(state, state)];
    }

    /// <summary>«вилучено», «закінчився», or nothing — the words the report uses, in the reader's language.</summary>
    internal static string State(ITexts texts, ResourceItem item, string language) =>
        item.IsRemoved
            ? texts.Resolve("materials.app.sheet.state.removed", language)
            : item.IsExhausted
                ? texts.Resolve("materials.app.sheet.state.exhausted", language)
                : string.Empty;
}
