namespace IBK.Bots.Core.Abstractions.Reports;

/// <summary>One line of a sheet's summary block: what it says, and the value beside it.</summary>
/// <param name="Label">The words.</param>
/// <param name="Value">The figure, already formatted the way the reader reads it.</param>
/// <param name="Raw">The figure as a spreadsheet stores it, so that a column of money stays a column of numbers; <see langword="null"/> for a sentence.</param>
public sealed record SummaryLine(string Label, string Value, object? Raw = null);

/// <summary>
/// One sheet of a workbook (plan/22 §4, 2026-10-13): a block of summary lines, then one or more tables under their
/// own headings. A single-table sheet is what the engine of part 19 renders; this is the shape a module's own
/// report takes when one table is not the answer — the materials report of plan/15 §13 is a summary and two blocks
/// on the first sheet, and a journal on each of the next.
/// </summary>
/// <param name="Name">The tab's name; the renderer trims what Excel refuses.</param>
/// <param name="Summary">The lines above the tables; empty for a plain journal.</param>
/// <param name="Tables">The tables, in order; each one's <see cref="ReportTable.Title"/> is its heading.</param>
public sealed record WorkbookSheet(string Name, IReadOnlyList<SummaryLine> Summary, IReadOnlyList<ReportTable> Tables);

/// <summary>A finished multi-sheet report: everything a spreadsheet needs, and nothing about how one is written.</summary>
/// <param name="Title">The workbook's name, written at the top of its first sheet.</param>
/// <param name="Subtitle">One line under it: the object, the day, the rule the figures follow.</param>
/// <param name="Sheets">The sheets, in order.</param>
/// <param name="RunAt">When it was made; the footer line of every sheet.</param>
public sealed record ReportWorkbook(string Title, string Subtitle, IReadOnlyList<WorkbookSheet> Sheets, DateTimeOffset RunAt);

/// <summary>
/// Turns a workbook into a document. Declared beside <see cref="IReportRenderer"/> and for the same reason: Core
/// and the modules describe what a report says, <c>IBK.Bots.Reporting</c> decides how it is drawn, and a process
/// built without that project still runs — the button answers that the format is not available.
/// </summary>
public interface IWorkbookRenderer
{
    /// <summary>Which document this one makes: one of <see cref="ReportFileKinds"/>.</summary>
    string Kind { get; }

    /// <summary>The bytes, ready to be sent as a document.</summary>
    Task<byte[]> RenderAsync(ReportWorkbook workbook, string language, CancellationToken cancellationToken);
}
