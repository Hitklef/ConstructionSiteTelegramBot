using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Reports;
using IBK.Bots.Core.Ui;
using Microsoft.Extensions.Options;

namespace IBK.Bots.Materials.Infrastructure.Reports;

/// <summary>
/// «📊 Звіти» (plan/15 §13, the owner's layout of 2026-10-13; the Mini App since 2026-10-15): the estimator's way to
/// the materials report — one <c>.xlsx</c> per object: the summary and the two blocks of positions on the first sheet,
/// then the journals of requests, receipts and acts, and the estimate itself. The figures are the four
/// <c>reports.materials_*</c> functions, run through the engine of part 19 under the read-only role; this operation
/// only arranges them into a workbook. With the Mini App published the button opens the «📊 Звіти» page, where the
/// report is read on the phone and saved as a file; without it the chat flow below asks the object and sends the file.
/// </summary>
internal sealed class MaterialsReportOperation(MaterialsWorkbook workbook, IUserModuleState state) : IModuleOperation
{
    public const string OperationCode = "materials.report";

    public string Code => OperationCode;

    public string ModuleCode => ModuleCodes.Materials;

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Office, RoleCodes.Admin];

    public string CaptionKey => "materials.op.report";

    public IFlow Flow { get; } = new MaterialsReportFlow(workbook, state);

    public string? PageRoute => MiniAppRoutes.ReportsList;
}

/// <summary>Object → the file, sent as soon as the object is known.</summary>
internal sealed class MaterialsReportFlow(MaterialsWorkbook workbook, IUserModuleState state) : IFlow
{
    public const string FlowCode = "materials.report";

    public const string ObjectStepCode = "object";

    public const string SendStepCode = "send";

    public string Code => FlowCode;

    public string ModuleCode => ModuleCodes.Materials;

    public string MenuKey => "materials.op.report";

    public IReadOnlyList<IStep> Steps { get; } =
    [
        new ObjectStep(ObjectStepCode, ModuleCodes.Materials, SendStepCode, state),
        new MaterialsReportStep(workbook),
    ];
}

/// <summary>
/// The step that does the work on entry: the four reports are run, the workbook is drawn and sent, and the flow
/// finishes with a line saying so. Nothing is asked here, so the step never renders a screen of its own — but a
/// step must be able to, which is what the hint under <see cref="RenderAsync"/> is for.
/// </summary>
internal sealed record MaterialsReportStep(MaterialsWorkbook Workbook) : UiStep(MaterialsReportFlow.SendStepCode, "materials.report.title", null)
{
    public override async Task<StepResult?> EnterAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        long objectId = context.Draft.ObjectId ?? 0;
        if (context.Site is not { } site)
        {
            return StepResult.Finish(new FlowResult(ProcessingStates.Failed, context.Text("materials.report.failed")));
        }

        MaterialsWorkbook.Outcome outcome = await Workbook.SendAsync(context.Bot, context.ChatId, context.User, site, context.Language, cancellationToken);
        return outcome switch
        {
            MaterialsWorkbook.Outcome.Sent => StepResult.Finish(new FlowResult(
                ProcessingStates.Done,
                context.Text("materials.report.done", site.Name),
                context.Text("materials.report.done.next"))
            {
                SubjectType = "object",
                SubjectId = objectId,
            }),
            MaterialsWorkbook.Outcome.Empty => StepResult.Finish(new FlowResult(ProcessingStates.Done, context.Text("materials.report.empty", site.Name))),
            MaterialsWorkbook.Outcome.Unavailable => StepResult.Finish(new FlowResult(ProcessingStates.Failed, context.Text("materials.report.unavailable"))),
            _ => StepResult.Finish(new FlowResult(ProcessingStates.Failed, context.Text("materials.report.failed"))),
        };
    }

    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Task.FromResult(new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text("materials.report.preparing"),
            string.Empty)
        {
            Keyboard = new ScreenKeyboard([]),
        });
    }

    public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken) =>
        Task.FromResult(StepResult.Menu);
}

/// <summary>
/// Builds and sends the materials workbook of one object. The four tables come from the engine (<see cref="IReportExecutor"/>,
/// the seeded definitions of <see cref="MaterialsModule.Reports"/>), so the labels, the money and the dates are
/// formatted exactly as the same reports read from 📈 Звіти; the summary lines are added up from the positions'
/// raw values the way the layout's «Звіт» tab adds its columns up.
/// </summary>
internal sealed class MaterialsWorkbook(
    IReports reports,
    IReportExecutor executor,
    IEnumerable<IWorkbookRenderer> renderers,
    IBotSender sender,
    IOptions<StorageOptions> storage,
    IClock clock,
    Core.Abstractions.Localization.ITexts texts)
{
    public enum Outcome
    {
        Sent,
        Empty,
        Unavailable,
        Failed,
    }

    private readonly IWorkbookRenderer? _renderer = renderers.FirstOrDefault(static renderer => renderer.Kind == ReportFileKinds.Xlsx);

    /// <summary>Whether this build can draw the <c>.xlsx</c> at all — the renderer is Reporting's, registered by the Host.</summary>
    public bool CanRender => _renderer is not null;

    /// <summary>Runs the four reports for the object, draws the workbook and sends it to the chat.</summary>
    public async Task<Outcome> SendAsync(string bot, long chatId, UserInfo person, ObjectInfo site, string language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(person);
        ArgumentNullException.ThrowIfNull(site);

        if (!CanRender)
        {
            return Outcome.Unavailable;
        }

        if (await FileAsync(site, language, cancellationToken) is not { } file)
        {
            return Outcome.Empty;
        }

        string directory = Path.Combine(storage.Value.DataDirectory, "reports");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, string.Create(CultureInfo.InvariantCulture, $"materials-{site.Id}-{Guid.NewGuid():N}.xlsx"));
        await File.WriteAllBytesAsync(path, file.Content, cancellationToken);
        try
        {
            DocumentResult sent = await sender.SendDocumentAsync(
                bot,
                chatId,
                new OutgoingDocument(file.Name, ReportFileKinds.MimeType(ReportFileKinds.Xlsx), Path: path, Caption: file.Caption),
                cancellationToken);
            return sent.IsSent ? Outcome.Sent : Outcome.Failed;
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    /// <summary>The workbook drawn: its bytes, its file name and the caption the chat shows; null when there is nothing to report or no renderer.</summary>
    public async Task<ReportFile?> FileAsync(ObjectInfo site, string language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(site);

        if (_renderer is null || await BuildAsync(site, language, cancellationToken) is not { } workbook)
        {
            return null;
        }

        byte[] content = await _renderer.RenderAsync(workbook, language, cancellationToken);
        return new ReportFile(FileName(site, workbook.RunAt), content, workbook.Title + " · " + workbook.Subtitle);
    }

    /// <summary>The drawn workbook: the name the phone saves it under, the bytes, the one-line caption.</summary>
    public sealed record ReportFile(string Name, ReadOnlyMemory<byte> Content, string Caption);

    /// <summary>The workbook, or <see langword="null"/> when the object has neither a sheet nor a request — nothing to report.</summary>
    public async Task<ReportWorkbook?> BuildAsync(ObjectInfo site, string language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(site);

        ReportAnswers answers = new();
        answers.SetIds("objects", [site.Id]);

        ReportTable? positions = await RunAsync(MaterialsReports.Positions, answers, language, cancellationToken);
        ReportTable? requests = await RunAsync(MaterialsReports.Requests, answers, language, cancellationToken);
        ReportTable? receipts = await RunAsync(MaterialsReports.Receipts, answers, language, cancellationToken);
        ReportTable? acts = await RunAsync(MaterialsReports.Acts, answers, language, cancellationToken);

        if (positions is null && requests is null)
        {
            return null;
        }

        DateTimeOffset now = clock.UtcNow;
        string today = Formats.FullDay(Formats.Today(clock));

        IReadOnlyList<ReportTable> blocks = positions is null ? [] : Split(positions, language);
        List<SummaryLine> summary = Summary(positions, language);

        List<WorkbookSheet> sheets =
        [
            new WorkbookSheet(Text("materials.report.sheet.summary", language), summary, blocks),
            new WorkbookSheet(Text("materials.report.sheet.requests", language), [], Journal(requests, Text("materials.report.sheet.requests", language))),
            new WorkbookSheet(Text("materials.report.sheet.receipts", language), [], Journal(receipts, Text("materials.report.sheet.receipts", language))),
            new WorkbookSheet(Text("materials.report.sheet.acts", language), [], Journal(acts, Text("materials.report.sheet.acts", language))),
        ];

        if (positions is not null)
        {
            sheets.Add(new WorkbookSheet(Text("materials.report.sheet.estimate", language), [], [Estimate(positions, language)]));
        }

        return new ReportWorkbook(
            Text("materials.report.workbook.title", language),
            Text("materials.report.workbook.subtitle", language, site.Name, today),
            sheets,
            now);
    }

    /// <summary>One of the four reports, as the engine runs it; <see langword="null"/> when there are no rows.</summary>
    private async Task<ReportTable?> RunAsync(string code, ReportAnswers answers, string language, CancellationToken cancellationToken)
    {
        if (await reports.FindAsync(code, cancellationToken) is not { } report)
        {
            return null;
        }

        ReportResult result = await executor.RunAsync(report, answers, language, cancellationToken);
        return result.Table;
    }

    /// <summary>A journal sheet's one table, titled; an empty journal is a table of headings over nothing.</summary>
    private static IReadOnlyList<ReportTable> Journal(ReportTable? table, string title) =>
        table is null ? [] : [table with { Title = title }];

    /// <summary>The positions, split into the layout's two blocks — on the sheet and beside it — without the column that told them apart.</summary>
    private List<ReportTable> Split(ReportTable positions, string language)
    {
        int flag = Index(positions, "off_sheet");
        IReadOnlyList<int> keep = [.. Enumerable.Range(0, positions.Columns.Count).Where(index => index != flag)];
        IReadOnlyList<ReportColumn> columns = [.. keep.Select(index => positions.Columns[index])];

        List<IReadOnlyList<ReportCell>> onSheet = [];
        List<IReadOnlyList<ReportCell>> offSheet = [];
        foreach (IReadOnlyList<ReportCell> row in positions.Rows)
        {
            bool off = flag >= 0 && flag < row.Count && row[flag].Text.Length > 0;
            (off ? offSheet : onSheet).Add([.. keep.Select(index => index < row.Count ? row[index] : ReportCell.Empty)]);
        }

        List<ReportTable> blocks = [Block(positions, columns, onSheet, Text("materials.report.block.sheet", language), language)];
        if (offSheet.Count > 0)
        {
            blocks.Add(Block(positions, columns, offSheet, Text("materials.report.block.off_sheet", language), language));
        }

        return blocks;
    }

    private static ReportTable Block(ReportTable source, IReadOnlyList<ReportColumn> columns, IReadOnlyList<IReadOnlyList<ReportCell>> rows, string title, string language) =>
        new(
            source.ReportCode,
            title,
            string.Empty,
            columns,
            rows,
            ReportValues.Totals(columns, rows, language).Where(static total => total.Column.Name is "bought_kop" or "left_value_kop").ToList(),
            source.Truncated,
            source.RunAt);

    /// <summary>The columns of the «ПВР» sheet, in the layout's order.</summary>
    private static readonly string[] EstimateColumns = ["pos_no", "name", "unit", "qty_plan", "price_plan_kop"];

    /// <summary>The estimate as it stands: the sheet's positions with their plan and plan price.</summary>
    private ReportTable Estimate(ReportTable positions, string language)
    {
        int flag = Index(positions, "off_sheet");
        IReadOnlyList<int> keep = [.. EstimateColumns.Select(name => Index(positions, name)).Where(static index => index >= 0)];
        IReadOnlyList<ReportColumn> columns = [.. keep.Select(index => positions.Columns[index])];
        IReadOnlyList<IReadOnlyList<ReportCell>> rows =
        [
            .. positions.Rows
                .Where(row => flag < 0 || flag >= row.Count || row[flag].Text.Length == 0)
                .Select(row => (IReadOnlyList<ReportCell>)[.. keep.Select(index => index < row.Count ? row[index] : ReportCell.Empty)]),
        ];

        return new ReportTable(positions.ReportCode, Text("materials.report.sheet.estimate", language), string.Empty, columns, rows, [], positions.Truncated, positions.RunAt);
    }

    /// <summary>The layout's «ПІДСУМОК»: the sums and counts over the positions' raw values.</summary>
    private List<SummaryLine> Summary(ReportTable? positions, string language)
    {
        decimal leftOnSheet = 0;
        decimal leftOffSheet = 0;
        decimal bought = 0;
        int overPlan = 0;
        int actedOverReceived = 0;
        int expected = 0;

        if (positions is not null)
        {
            int flag = Index(positions, "off_sheet");
            int left = Index(positions, "left_value_kop");
            int boughtAt = Index(positions, "bought_kop");
            int plan = Index(positions, "qty_plan");
            int received = Index(positions, "qty_received");
            int acted = Index(positions, "qty_acted");
            int waiting = Index(positions, "qty_expected");

            foreach (IReadOnlyList<ReportCell> row in positions.Rows)
            {
                bool off = flag >= 0 && row[flag].Text.Length > 0;
                decimal value = Number(row, left);
                if (off)
                {
                    leftOffSheet += value;
                }
                else
                {
                    leftOnSheet += value;
                }

                bought += Number(row, boughtAt);
                if (!off && plan >= 0 && row[plan].Value is not null && Number(row, received) > Number(row, plan))
                {
                    overPlan++;
                }

                if (Number(row, acted) > Number(row, received))
                {
                    actedOverReceived++;
                }

                if (Number(row, waiting) > 0)
                {
                    expected++;
                }
            }
        }

        return
        [
            Money("materials.report.summary.left_sheet", leftOnSheet, language),
            Money("materials.report.summary.left_off_sheet", leftOffSheet, language),
            Money("materials.report.summary.left_total", leftOnSheet + leftOffSheet, language),
            Money("materials.report.summary.bought", bought, language),
            Count("materials.report.summary.over_plan", overPlan, language),
            Count("materials.report.summary.acted_over", actedOverReceived, language),
            Count("materials.report.summary.expected", expected, language),
            new SummaryLine(Text("materials.report.summary.rule", language), string.Empty),
        ];
    }

    private SummaryLine Money(string key, decimal hryvnias, string language) =>
        new(Text(key, language), Formats.Money((long)Math.Round(hryvnias * 100m, MidpointRounding.AwayFromZero), language), hryvnias);

    private SummaryLine Count(string key, int count, string language) =>
        new(Text(key, language), count.ToString(CultureInfo.InvariantCulture), (long)count);

    private string Text(string key, string language, params object?[] arguments) => texts.Resolve(key, language, arguments);

    private static int Index(ReportTable table, string column)
    {
        for (int index = 0; index < table.Columns.Count; index++)
        {
            if (table.Columns[index].Name == column)
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>A cell's number: money cells carry hryvnias, number cells their value; anything else is nothing.</summary>
    private static decimal Number(IReadOnlyList<ReportCell> row, int index) =>
        index >= 0 && index < row.Count && row[index].Value is { } value
            ? value switch
            {
                decimal exact => exact,
                long whole => whole,
                int small => small,
                double wide => (decimal)wide,
                _ => 0,
            }
            : 0;

    /// <summary>What the phone saves the workbook as: the object's code and the day, sanitised.</summary>
    internal static string FileName(ObjectInfo site, DateTimeOffset at) =>
        ReportCards.Sanitise("Матеріали_" + site.Code + "_" + Formats.Local(at).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) + ".xlsx";
}

/// <summary>The codes of this module's reports in <c>core.reports</c> (plan/15 §13, plan/22 §4).</summary>
public static class MaterialsReports
{
    public const string Positions = "materials.positions";

    public const string Requests = "materials.requests";

    public const string Receipts = "materials.receipts";

    public const string Acts = "materials.acts";
}
