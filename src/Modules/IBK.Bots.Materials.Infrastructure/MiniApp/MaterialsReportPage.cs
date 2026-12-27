using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Materials.Infrastructure.Reports;

namespace IBK.Bots.Materials.Infrastructure.MiniApp;

/// <summary>
/// «📊 Звіт по матеріалах» on the phone (owner, 2026-10-15: the report opens in the Mini App first, and the file is a
/// button on it). Without an object the page offers the person's objects; with one it draws the same workbook the chat
/// sends — the summary, the two blocks of positions, the three journals and the estimate — as sections of one page,
/// with «⬇️ Завантажити .xlsx» leading to <see cref="MaterialsReportFilePage"/>. The figures are the engine's, so what
/// is read here is what the file says.
/// </summary>
internal sealed class MaterialsReportPage : IMiniAppPageProvider
{
    public const string PageRoute = "materials/report";

    private readonly MaterialsWorkbook _workbook;
    private readonly IObjectDirectory _objects;
    private readonly ITexts _texts;

    public MaterialsReportPage(MaterialsWorkbook workbook, IObjectDirectory objects, ITexts texts)
    {
        _workbook = workbook;
        _objects = objects;
        _texts = texts;
    }

    public string Route => PageRoute;

    public string ModuleCode => ModuleCodes.Materials;

    public string TitleKey => "materials.app.report.title";

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Office, RoleCodes.Admin];

    /// <summary>Reached from «📊 Звіти», not from the home screen: the list of reports is the platform's page.</summary>
    public bool OnHome => false;

    public bool OnReports => true;

    public async Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string language = context.Language;
        string title = _texts.Resolve(TitleKey, language);
        MiniAppLink back = new(MiniAppRoutes.ReportsList, _texts.Resolve("materials.app.report.back", language));

        if (Site(context) is not { } site)
        {
            // No object asked, or one this person may not see: the objects they may, one button each — and straight
            // to the report when there is only one, because a choice of one is not a choice.
            IReadOnlyList<ObjectInfo> sites = Sites(context.Person);
            if (sites.Count == 1)
            {
                return await ReportAsync(sites[0], title, back, language, cancellationToken).ConfigureAwait(false);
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

        return await ReportAsync(site, title, back, language, cancellationToken).ConfigureAwait(false);
    }

    private async Task<MiniAppPage> ReportAsync(ObjectInfo site, string title, MiniAppLink back, string language, CancellationToken cancellationToken)
    {
        ReportWorkbook? workbook = await _workbook.BuildAsync(site, language, cancellationToken).ConfigureAwait(false);
        if (workbook is null)
        {
            return new MiniAppPage(title)
            {
                Lead = site.Name,
                Empty = _texts.Resolve("materials.report.empty", language, site.Name),
                Links = [back, MiniAppLink.Close(_texts.Resolve("app.back.chat", language))],
            };
        }

        List<MiniAppSection> sections = [];
        foreach (WorkbookSheet sheet in workbook.Sheets)
        {
            if (sheet.Summary.Count > 0)
            {
                sections.Add(new MiniAppSection(sheet.Name)
                {
                    Lines = [.. sheet.Summary.Select(static line => new MiniAppLine(line.Label, line.Value))],
                });
            }

            foreach (ReportTable table in sheet.Tables)
            {
                sections.Add(new MiniAppSection(table.Title.Length > 0 ? table.Title : sheet.Name)
                {
                    Table = new MiniAppTable(table.Columns, table.Rows) { Totals = table.Totals, Truncated = table.Truncated },
                    Empty = _texts.Resolve("materials.app.report.nothing", language),
                });
            }
        }

        List<MiniAppLink> links = [];
        if (_workbook.CanRender)
        {
            links.Add(MiniAppLink.Download(
                MiniAppRoutes.With(MaterialsReportFilePage.PageRoute, "object", site.Id),
                _texts.Resolve("materials.app.report.download", language),
                MaterialsWorkbook.FileName(site, workbook.RunAt)));
        }

        links.Add(back);
        links.Add(MiniAppLink.Close(_texts.Resolve("app.back.chat", language)));

        return new MiniAppPage(workbook.Title)
        {
            Lead = workbook.Subtitle,
            Sections = sections,
            Notes = workbook.Sheets.Any(static sheet => sheet.Tables.Any(static table => table.Truncated))
                ? [_texts.Resolve("app.report.truncated", language)]
                : [],
            Links = links,
        };
    }

    /// <summary>The object of the address, when this person may see it (SECURITY §5: ownership on every request).</summary>
    internal ObjectInfo? Site(MiniAppContext context) =>
        context.Query.Number("object") is { } asked && context.Person.CanUseObject(asked)
            ? _objects.FindById(asked)
            : null;

    internal IReadOnlyList<ObjectInfo> Sites(UserInfo person) =>
        person.AllObjects
            ? _objects.Active()
            : [.. person.ObjectIds.Select(_objects.FindById).Where(static site => site is not null).Select(static site => site!)];
}

/// <summary>
/// The report as the file the page's «⬇️ Завантажити .xlsx» saves — the same workbook, drawn by Reporting's renderer.
/// It is a page of the app like any other, so the catalogue, the roles and the ownership check are the same ones;
/// only the answer is bytes instead of markup.
/// </summary>
internal sealed class MaterialsReportFilePage : IMiniAppPageProvider
{
    public const string PageRoute = "materials/report/xlsx";

    private readonly MaterialsWorkbook _workbook;
    private readonly MaterialsReportPage _page;
    private readonly ITexts _texts;

    public MaterialsReportFilePage(MaterialsWorkbook workbook, MaterialsReportPage page, ITexts texts)
    {
        _workbook = workbook;
        _page = page;
        _texts = texts;
    }

    public string Route => PageRoute;

    public string ModuleCode => ModuleCodes.Materials;

    public string TitleKey => "materials.app.report.title";

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Office, RoleCodes.Admin];

    public bool OnHome => false;

    public async Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string language = context.Language;
        string title = _texts.Resolve(TitleKey, language);
        if (_page.Site(context) is not { } site)
        {
            return new MiniAppPage(title) { Lead = _texts.Resolve("materials.app.report.pick", language) };
        }

        MaterialsWorkbook.ReportFile? file = await _workbook.FileAsync(site, language, cancellationToken).ConfigureAwait(false);
        return file is null
            ? new MiniAppPage(title) { Lead = _texts.Resolve(_workbook.CanRender ? "materials.report.empty" : "materials.report.unavailable", language, site.Name) }
            : new MiniAppPage(title) { File = new MiniAppFile(file.Name, ReportFileKinds.MimeType(ReportFileKinds.Xlsx), file.Content) };
    }
}
