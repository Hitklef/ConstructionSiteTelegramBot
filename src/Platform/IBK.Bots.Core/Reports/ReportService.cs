using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Reports;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Reports;

/// <summary>
/// What happens between ▶ and an answer (plan/19 §4). The wizard's screens are about asking; this is about running,
/// and it is one place rather than one per screen because everything here has to be true of every report: the roles
/// are checked again, the count is checked before the query, the run is recorded whichever way it ends, and the two
/// file buttons are offered only when there is something to render.
/// </summary>
public sealed partial class ReportService(
    IReports reports,
    IReportExecutor executor,
    ReportCards cards,
    IMiniAppLinks links,
    ITexts texts,
    ILogger<ReportService> logger)
{
    /// <summary>The reports this person may run right now: switched on, and allowed to one of their roles.</summary>
    public async Task<IReadOnlyList<ReportInfo>> AvailableAsync(UserInfo person, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(person);

        IReadOnlyList<ReportInfo> active = await reports.ActiveAsync(cancellationToken);
        return [.. active.Where(report => report.AllowedRoles.Count == 0 || report.AllowedRoles.Any(person.HasRole))];
    }

    /// <summary>The report this conversation is about; <see langword="null"/> when the draft names none or it is gone.</summary>
    public async Task<ReportInfo?> FindAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ReportWizard.Report(context.Draft) is { Length: > 0 } code ? await reports.FindAsync(code, cancellationToken) : null;
    }

    /// <summary>What "від першого запису" and "до останнього" mean for this question.</summary>
    public Task<(DateOnly First, DateOnly Last)> BoundsAsync(ReportParameter parameter, CancellationToken cancellationToken) =>
        executor.BoundsAsync(parameter, cancellationToken);

    /// <summary>
    /// Runs it, records it, and says what happened. Four endings, and only one of them is a failure: rows, no rows,
    /// a report that took too long, and a report that broke. The person is told which in a sentence; the history
    /// keeps the detail.
    /// </summary>
    public async Task<StepResult> RunAsync(FlowContext context, ReportInfo report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(report);

        // The roles are checked here as well as when the report was chosen: between the two taps an administrator
        // may have taken the role away, and a list is never a permission (SECURITY §3).
        if (report.AllowedRoles.Count > 0 && !report.AllowedRoles.Any(context.User.HasRole))
        {
            return StepResult.Finish(new FlowResult(ProcessingStates.Failed, context.Text("report.forbidden")));
        }

        ReportAnswers answers = ReportWizard.Answers(context.Draft);
        string parameters = answers.ToJson(report);

        if (!await executor.AnyAsync(report, answers, cancellationToken))
        {
            long empty = await reports.StartAsync(report.Id, context.User.Id, parameters, cancellationToken);
            await reports.FinishAsync(empty, ReportRunStatuses.Empty, 0, 0, false, null, cancellationToken);
            return StepResult.Stay(context.Text("report.empty"));
        }

        long runId = await reports.StartAsync(report.Id, context.User.Id, parameters, cancellationToken);
        ReportResult result = await executor.RunAsync(report, answers, context.Language, cancellationToken);

        if (result.Table is not { } table)
        {
            string status = result.Failure?.Status ?? ReportRunStatuses.Failed;
            await reports.FinishAsync(runId, status, result.DurationMs, null, false, result.Failure?.Detail, cancellationToken);
            LogFailed(logger, report.Code, status, result.DurationMs, result.Failure?.Detail ?? string.Empty);
            return status == ReportRunStatuses.Empty
                ? StepResult.Stay(context.Text("report.empty"))
                : StepResult.Finish(new FlowResult(
                    ProcessingStates.Failed,
                    context.Text(status == ReportRunStatuses.Timeout ? "report.timeout" : "report.failed")));
        }

        await reports.FinishAsync(runId, ReportRunStatuses.Done, result.DurationMs, table.Rows.Count, table.Truncated, null, cancellationToken);
        context.Draft.Set(ReportWizard.RunKey, runId);
        LogRan(logger, report.Code, context.User.Id, table.Rows.Count, result.DurationMs);

        return StepResult.Finish(new FlowResult(
            ProcessingStates.Done,
            cards.Name(report, context.Language) + " · " + cards.Filters(report, answers, context.Language),
            context.Text("report.done.next"),
            cards.Summary(table, context.Language),
            Actions(runId, context.Language),
            "report_run",
            runId));
    }

    /// <summary>
    /// The finished table, built again from a recorded run — what the render job needs, and what 🔁 re-runs. The
    /// answers come from the row rather than from the draft, so a report re-run a week later asks the database the
    /// same question it asked then.
    /// </summary>
    public async Task<(ReportInfo Report, ReportTable Table)?> RebuildAsync(ReportRun run, string language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);

        IReadOnlyList<ReportInfo> all = await reports.ActiveAsync(cancellationToken);
        if (all.FirstOrDefault(report => report.Id == run.ReportId) is not { } report)
        {
            return null;
        }

        ReportAnswers answers = ReportAnswers.Parse(run.Parameters);
        ReportResult result = await executor.RunAsync(report, answers, language, cancellationToken);
        return result.Table is { } table
            ? (report, table with
            {
                Title = cards.Name(report, language),
                Filters = cards.Filters(report, answers, language),
            })
            : null;
    }

    /// <summary>
    /// The buttons under a finished report (plan/19 §4). Three of them always, and the fourth — 🗂 Таблиця, which
    /// plan/19 left for part 20 — only where there is a Mini App to open: on a deployment with no domain yet
    /// <see cref="IMiniAppLinks"/> returns nothing and the row is the three it has always been.
    /// </summary>
    public IReadOnlyList<ScreenButton> Actions(long runId, string language)
    {
        List<ScreenButton> buttons =
        [
            new ScreenButton("📄 PDF", ReportCallbacks.File(runId, ReportFileKinds.Pdf)),
            new ScreenButton("📊 Excel", ReportCallbacks.File(runId, ReportFileKinds.Xlsx)),
            new ScreenButton("🔁", ReportCallbacks.Again(runId)),
        ];

        if (links.Button(texts.Resolve("report.table", language), MiniAppRoutes.With(MiniAppRoutes.Report, "run", runId)) is { } table)
        {
            buttons.Add(table);
        }

        return buttons;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Report {Report} run by {UserId}: {Rows} row(s) in {DurationMs} ms")]
    private static partial void LogRan(ILogger logger, string report, long userId, int rows, int durationMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Report {Report} ended as {Status} after {DurationMs} ms: {Detail}")]
    private static partial void LogFailed(ILogger logger, string report, string status, int durationMs, string detail);
}
