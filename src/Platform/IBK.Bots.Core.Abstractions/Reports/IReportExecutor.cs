namespace IBK.Bots.Core.Abstractions.Reports;

/// <summary>Why a run did not produce a table, when it did not.</summary>
/// <param name="Status">One of <see cref="ReportRunStatuses"/>: <c>empty</c>, <c>failed</c> or <c>timeout</c>.</param>
/// <param name="Detail">What went wrong, for the history and the log; never shown to the person as it is.</param>
public sealed record ReportFailure(string Status, string? Detail = null);

/// <summary>
/// The result of running a report: a table, or the reason there is none. It is a pair rather than an exception
/// because "за цими фільтрами записів нема" and "функція впала" are both ordinary answers to ▶, and only one of
/// them is a fault.
/// </summary>
/// <param name="Table">The rows, when there are any.</param>
/// <param name="Failure">Why there are none, otherwise.</param>
/// <param name="DurationMs">How long the database took.</param>
public sealed record ReportResult(ReportTable? Table, ReportFailure? Failure, int DurationMs)
{
    public bool Ok => Table is not null;
}

/// <summary>
/// Runs a report's SQL function (plan/19 §4). Everything it does happens on the <c>ReportsReadOnly</c> connection,
/// under <c>ibk_reports_ro</c>, inside a read-only transaction with the statement timeout the plan sets: a report is
/// a question, and a question that could change an answer would not be one.
/// </summary>
public interface IReportExecutor
{
    /// <summary>
    /// Whether this report with these answers would return anything at all — asked before running it, because the
    /// honest answer to an impossible combination of filters is a sentence, not an empty file (plan/19 §4).
    /// </summary>
    Task<bool> AnyAsync(ReportInfo report, ReportAnswers answers, CancellationToken cancellationToken);

    /// <summary>Runs it, formats every cell in this language, and adds up what is addable.</summary>
    Task<ReportResult> RunAsync(ReportInfo report, ReportAnswers answers, string language, CancellationToken cancellationToken);

    /// <summary>
    /// Resolves what "від першого запису" and "до останнього" mean for one parameter, by asking the two helper
    /// functions of this part. Falls back to the day the installation began and to today, which are correct bounds
    /// and duller ones.
    /// </summary>
    Task<(DateOnly First, DateOnly Last)> BoundsAsync(ReportParameter parameter, CancellationToken cancellationToken);
}
