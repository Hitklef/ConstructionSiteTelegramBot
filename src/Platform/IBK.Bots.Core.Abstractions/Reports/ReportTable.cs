namespace IBK.Bots.Core.Abstractions.Reports;

/// <summary>
/// How a column is read (plan/19 §4, DB_SCHEMA §5). The words come out of the function's own <c>COMMENT</c>, which
/// is where a report's author writes them, and they decide three things at once: the header, how the value is
/// written, and which side of the cell it sits on. A column nobody described is text, right-aligned by nothing.
/// </summary>
public static class ReportColumnFormats
{
    /// <summary>Kopiykas in the database, hryvnias on the page.</summary>
    public const string Money = "money";

    public const string Date = "date";

    /// <summary>An instant, shown in Kyiv time — every date this system shows is Kyiv's (plan/05 §4).</summary>
    public const string DateTime = "datetime";

    public const string Number = "number";

    /// <summary>A fraction in the database, a percentage on the page.</summary>
    public const string Percent = "percent";

    public const string Text = "text";

    public static IReadOnlyList<string> All { get; } = [Money, Date, DateTime, Number, Percent, Text];

    public static bool IsKnown(string? format) => format is not null && All.Contains(format, StringComparer.Ordinal);

    /// <summary>Whether the values line up on the right — numbers do, words do not.</summary>
    public static bool IsNumeric(string format) => format is Money or Number or Percent;

    /// <summary>Whether a column of this kind is worth adding up under the table.</summary>
    public static bool IsAddable(string format) => format is Money or Number;
}

/// <summary>One column of a result.</summary>
/// <param name="Name">The name the SQL function gave it; the key of the comment's JSON.</param>
/// <param name="Label">What the header says, in the reader's language.</param>
/// <param name="Format">One of <see cref="ReportColumnFormats"/>.</param>
public sealed record ReportColumn(string Name, string Label, string Format);

/// <summary>
/// One cell, twice: as it reads and as it is. The text is what a person sees — formatted once, by the executor, in
/// their language and Kyiv's time — and the value is what a spreadsheet needs, so that a column of money is a column
/// of numbers in Excel and not a column of strings somebody has to retype.
/// </summary>
/// <param name="Text">The formatted value; empty for a null.</param>
/// <param name="Value">The raw value, or <see langword="null"/>.</param>
public sealed record ReportCell(string Text, object? Value)
{
    public static ReportCell Empty { get; } = new(string.Empty, null);
}

/// <summary>A column worth adding up, and its sum — the line under the table.</summary>
/// <param name="Column">Which column.</param>
/// <param name="Total">The sum, formatted the way the column is.</param>
public sealed record ReportTotal(ReportColumn Column, string Total);

/// <summary>
/// A finished report: everything a message, a PDF and a spreadsheet each need, and nothing about any of them. It is
/// the one thing the renderers of <c>IBK.Bots.Reporting</c> are given, which is what lets Core stay unaware that
/// either format exists.
/// </summary>
/// <param name="ReportCode">Which report this is.</param>
/// <param name="Title">Its name in the reader's language.</param>
/// <param name="Filters">One line saying what was asked for: the period, the objects, the people.</param>
/// <param name="Columns">The headers.</param>
/// <param name="Rows">The rows, in the order the function returned them.</param>
/// <param name="Totals">The sums under the addable columns; empty when there are none.</param>
/// <param name="Truncated">Whether the row limit cut it short — known, not guessed (the query asks for one more).</param>
/// <param name="RunAt">When it was run; the footer of every rendered page.</param>
public sealed record ReportTable(
    string ReportCode,
    string Title,
    string Filters,
    IReadOnlyList<ReportColumn> Columns,
    IReadOnlyList<IReadOnlyList<ReportCell>> Rows,
    IReadOnlyList<ReportTotal> Totals,
    bool Truncated,
    DateTimeOffset RunAt)
{
    public bool IsEmpty => Rows.Count == 0;
}

/// <summary>
/// Turns a finished table into a document (plan/19 §4). Core declares it and never implements it: the two renderers
/// live in <c>IBK.Bots.Reporting</c>, and the Host is what puts the two sides together — which is why a change to
/// how a PDF is drawn cannot possibly change how a report is run.
/// </summary>
public interface IReportRenderer
{
    /// <summary>Which document this one makes: one of <see cref="ReportFileKinds"/>.</summary>
    string Kind { get; }

    /// <summary>The bytes, ready to be sent as a document.</summary>
    Task<byte[]> RenderAsync(ReportTable table, string language, CancellationToken cancellationToken);
}
