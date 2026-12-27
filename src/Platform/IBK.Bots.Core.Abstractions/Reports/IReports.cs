namespace IBK.Bots.Core.Abstractions.Reports;

/// <summary>
/// A report as the engine works with it: the definition the module declared, plus the row's identity and the one
/// column an administrator owns. It is read from <c>core.reports</c> rather than from the catalogue in memory,
/// because between two deployments the database is where a report can change.
/// </summary>
/// <param name="Id">The row; a run points at it.</param>
/// <param name="Code">The definition's code.</param>
/// <param name="ModuleCode">Whose report it is; decides the emoji and the breadcrumb.</param>
/// <param name="NameKey">Resource key of the name people read.</param>
/// <param name="DescriptionKey">Resource key of the line under it, when there is one.</param>
/// <param name="FunctionName">The schema-qualified <c>reports.*</c> function.</param>
/// <param name="AllowedRoles">Who may run it; empty means everybody who can see the entry.</param>
/// <param name="RowLimit">How many rows a run may return.</param>
/// <param name="SortOrder">Where it sits in its module's list.</param>
/// <param name="Parameters">The questions, in the order they are asked and the function's arguments are passed.</param>
public sealed record ReportInfo(
    long Id,
    string Code,
    string ModuleCode,
    string NameKey,
    string? DescriptionKey,
    string FunctionName,
    IReadOnlyList<string> AllowedRoles,
    int RowLimit,
    int SortOrder,
    IReadOnlyList<ReportParameter> Parameters);

/// <summary>
/// One press of ▶ (DB_SCHEMA §1.8 <c>core.report_runs</c>): what was asked, how it went, and the two files it was
/// rendered into. The files are the point of keeping it — the second person who wants the same PDF gets the one
/// Telegram already has.
/// </summary>
/// <param name="Id">The run.</param>
/// <param name="ReportId">Which report.</param>
/// <param name="UserId">Who ran it.</param>
/// <param name="Parameters">The answers, as JSON — enough to run it again without asking anything.</param>
/// <param name="StartedAt">When.</param>
/// <param name="Status">One of <see cref="ReportRunStatuses"/>.</param>
/// <param name="RowCount">How many rows came back.</param>
/// <param name="Truncated">Whether <c>RowLimit</c> cut it short.</param>
/// <param name="PdfFileId">The rendered PDF in <c>core.files</c>, once there is one.</param>
/// <param name="XlsxFileId">The rendered spreadsheet.</param>
public sealed record ReportRun(
    long Id,
    long ReportId,
    long UserId,
    string Parameters,
    DateTimeOffset StartedAt,
    string Status,
    int? RowCount,
    bool Truncated,
    long? PdfFileId,
    long? XlsxFileId);

/// <summary>
/// The reports catalogue and the run history, as the engine reads and writes them (plan/19 §4). Everything here is
/// about <c>core</c>'s own three tables; running a report is <see cref="IReportExecutor"/>'s business, on a different
/// connection and under a different role.
/// </summary>
public interface IReports
{
    /// <summary>Every report that is switched on, in module and sort order.</summary>
    Task<IReadOnlyList<ReportInfo>> ActiveAsync(CancellationToken cancellationToken);

    /// <summary>One report by its code, whether or not it is switched on; <see langword="null"/> when there is none.</summary>
    Task<ReportInfo?> FindAsync(string code, CancellationToken cancellationToken);

    /// <summary>Records that a run has begun and returns its id.</summary>
    Task<long> StartAsync(long reportId, long userId, string parameters, CancellationToken cancellationToken);

    /// <summary>Records how it ended.</summary>
    Task FinishAsync(long runId, string status, int durationMs, int? rowCount, bool truncated, string? detail, CancellationToken cancellationToken);

    /// <summary>What this person ran last, for 🔁 Повторити.</summary>
    Task<ReportRun?> LastAsync(long userId, long reportId, CancellationToken cancellationToken);

    /// <summary>One run by its id.</summary>
    Task<ReportRun?> GetAsync(long runId, CancellationToken cancellationToken);

    /// <summary>Remembers which file this run was rendered into.</summary>
    Task AttachAsync(long runId, string kind, long fileId, CancellationToken cancellationToken);
}

/// <summary>The two documents a run can be rendered into; the same words <c>core.files.kind</c> uses (DB_SCHEMA §1.7).</summary>
public static class ReportFileKinds
{
    public const string Pdf = "report_pdf";

    public const string Xlsx = "report_xlsx";

    public static IReadOnlyList<string> All { get; } = [Pdf, Xlsx];

    public static bool IsKnown(string? kind) => kind is not null && All.Contains(kind, StringComparer.Ordinal);

    /// <summary>What the finished file is called when it reaches a phone.</summary>
    public static string Extension(string kind) => kind == Xlsx ? "xlsx" : "pdf";

    public static string MimeType(string kind) =>
        kind == Xlsx
            ? "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
            : "application/pdf";
}
