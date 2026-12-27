using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Reports;
using Microsoft.Extensions.Options;

namespace IBK.Bots.Core.MiniApp;

/// <summary>
/// A report run as a table — the <c>🗂 Таблиця</c> button plan/19 §4 left for this part. It is the page that most
/// justifies the Mini App: a chat can show five rows and a file has to be downloaded, while a table on a phone is the
/// thing somebody actually wanted when they asked for a report of two hundred lines.
/// <para>
/// The rows are fetched by running the report again rather than by keeping them anywhere, which is part 19's own
/// decision (<c>ReportRenderService</c>: "the honest document is the one that matches the database when it was
/// drawn") and here it also pays for the paging: the executor already caps at the report's row limit, and a page of
/// a hundred is a slice of what came back.
/// </para>
/// </summary>
internal sealed class ReportTablePage : IMiniAppPageProvider
{
    private readonly IReports _reports;
    private readonly ReportService _service;
    private readonly ITexts _texts;
    private readonly IOptionsMonitor<Abstractions.Configuration.MiniAppOptions> _options;

    public ReportTablePage(
        IReports reports,
        ReportService service,
        ITexts texts,
        IOptionsMonitor<Abstractions.Configuration.MiniAppOptions> options)
    {
        _reports = reports;
        _service = service;
        _texts = texts;
        _options = options;
    }

    public string Route => MiniAppRoutes.Report;

    public string ModuleCode => ModuleCodes.Core;

    public string TitleKey => "app.report.title";

    /// <summary>Empty: who may see a report is the report's own business, checked below against its definition.</summary>
    public IReadOnlyList<string> AllowedRoles => [];

    /// <summary>A table needs a run to be a table; it is reached from the button under a report, never from the home screen.</summary>
    public bool OnHome => false;

    public async Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string language = context.Language;
        if (context.Query.Number("run") is not { } runId)
        {
            return Refused(_texts.Resolve("app.report.pick", language), language);
        }

        ReportRun? run = await _reports.GetAsync(runId, cancellationToken).ConfigureAwait(false);
        if (run is null)
        {
            return Refused(_texts.Resolve("app.report.gone", language), language);
        }

        // Ownership first, and on its own: a run is somebody's, and running the report again for a person it does not
        // belong to would be doing the work before asking whether to (SECURITY §5: ownership on every request).
        if (run.UserId != context.Person.Id)
        {
            return Refused(_texts.Resolve("app.report.gone", language), language);
        }

        (ReportInfo Report, ReportTable Table)? rebuilt =
            await _service.RebuildAsync(run, language, cancellationToken).ConfigureAwait(false);
        if (rebuilt is not { } result)
        {
            return Refused(_texts.Resolve("app.report.gone", language), language);
        }

        // And the report's own roles again, because a list is never a permission and the run may be older than the
        // day this person stopped being allowed to see what it says.
        if (result.Report.AllowedRoles.Count > 0 && !result.Report.AllowedRoles.Any(context.Person.HasRole))
        {
            return Refused(_texts.Resolve("app.report.gone", language), language);
        }

        int size = Math.Max(10, _options.CurrentValue.PageSize);
        int pages = Math.Max(1, (result.Table.Rows.Count + size - 1) / size);
        int page = Math.Clamp(context.Query.Page(), 1, pages);
        IReadOnlyList<IReadOnlyList<ReportCell>> slice = [.. result.Table.Rows.Skip((page - 1) * size).Take(size)];

        List<string> notes = [];
        if (result.Table.Truncated)
        {
            notes.Add(_texts.Resolve("app.report.truncated", language));
        }

        return new MiniAppPage(result.Table.Title)
        {
            Lead = result.Table.Filters,
            Table = new MiniAppTable(result.Table.Columns, slice)
            {
                Totals = result.Table.Totals,
                Truncated = result.Table.Truncated,
                Page = page,
                Pages = pages,
            },
            Empty = _texts.Resolve("app.report.empty", language),
            Notes = notes,
            Links = [MiniAppLink.Close(_texts.Resolve("app.back.chat", language))],
        };
    }

    private MiniAppPage Refused(string message, string language) =>
        new(_texts.Resolve("app.report.title", language))
        {
            Lead = message,
            Links = [MiniAppLink.Close(_texts.Resolve("app.back.chat", language))],
        };
}
