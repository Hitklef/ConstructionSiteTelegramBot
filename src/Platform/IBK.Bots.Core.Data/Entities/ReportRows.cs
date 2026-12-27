namespace IBK.Bots.Core.Data.Entities;

/// <summary>
/// <c>core.reports</c> (DB_SCHEMA §1.8): a report as the database knows it. Everything here except
/// <see cref="IsActive"/> is copied from the module's <c>ReportDefinition</c> on every start — the code is the
/// source of truth for what a report <em>is</em>. <see cref="IsActive"/> is the one column the seeder reads and
/// never writes: switching a report off is an administrator's decision (part 18), and a decision that a deployment
/// silently undid would be worse than no switch at all.
/// </summary>
public sealed class ReportDefinitionRow
{
    public long Id { get; set; }

    public required string ModuleCode { get; set; }

    /// <summary>The definition's code — <c>staffing.by_day</c> — and the natural key the seeder upserts by.</summary>
    public required string Code { get; set; }

    public required string NameKey { get; set; }

    public string? DescriptionKey { get; set; }

    /// <summary>Schema-qualified: <c>reports.staffing_by_day</c>.</summary>
    public required string FunctionName { get; set; }

    public int SortOrder { get; set; }

    /// <summary>An administrator's switch; the seeder never writes it.</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>Who may run it; empty means everybody the owning module is available to.</summary>
    public string[] AllowedRoles { get; set; } = [];

    public int RowLimit { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public List<ReportParameterRow> Parameters { get; } = [];
}

/// <summary>
/// <c>core.report_parameters</c> (DB_SCHEMA §1.8): one question, stored. The wizard is built from these rows and not
/// from the definition in memory, so an administrator who reorders or re-hints a report in part 18 changes what
/// people are asked without a deployment.
/// </summary>
public sealed class ReportParameterRow
{
    public long Id { get; set; }

    public long ReportId { get; set; }

    public required string Code { get; set; }

    /// <summary>One of <c>ReportParameterTypes</c>.</summary>
    public required string Type { get; set; }

    public bool Required { get; set; }

    /// <summary>One of <c>ReportDefaultRules</c>, or <see langword="null"/>.</summary>
    public string? DefaultRule { get; set; }

    public string? HintKey { get; set; }

    public int SortOrder { get; set; }

    /// <summary>The code of the parameter this one narrows (<c>foremen</c> → <c>objects</c>).</summary>
    public string? DependsOn { get; set; }

    /// <summary>The choices of an <c>enum</c> parameter, as JSON; <see langword="null"/> for every other type.</summary>
    public string? Options { get; set; }
}

/// <summary>
/// <c>core.report_runs</c> (DB_SCHEMA §1.8): one press of ▶ Сформувати. It is history and cache in one row — what
/// was asked, how long it took, how much came back, and the two Telegram file ids of the rendered documents, which
/// is what lets the second person who wants the same PDF have it without the database being touched again.
/// </summary>
public sealed class ReportRunRow
{
    public long Id { get; set; }

    public long ReportId { get; set; }

    public long UserId { get; set; }

    /// <summary>The answers, as JSON: the exact arguments the function was called with, so 🔁 needs nothing else.</summary>
    public required string Parameters { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public int? DurationMs { get; set; }

    public int? RowCount { get; set; }

    /// <summary>Whether <c>row_limit</c> cut the result short — known because the query asks for one row more.</summary>
    public bool Truncated { get; set; }

    /// <summary>One of <c>ReportRunStatuses</c>.</summary>
    public required string Status { get; set; }

    public long? PdfFileId { get; set; }

    public long? XlsxFileId { get; set; }

    /// <summary>What went wrong, for the history; the person is told something shorter.</summary>
    public string? Error { get; set; }
}
