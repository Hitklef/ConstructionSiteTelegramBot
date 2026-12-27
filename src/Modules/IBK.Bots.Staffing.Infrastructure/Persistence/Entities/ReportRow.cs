namespace IBK.Bots.Staffing.Infrastructure.Persistence.Entities;

/// <summary>
/// <c>staffing.reports</c> (DB_SCHEMA §3). The model exists for the migration; the store reads and writes these
/// columns through Npgsql, as every other store in this solution does.
/// </summary>
public sealed class ReportRow
{
    public long Id { get; set; }

    public long ObjectId { get; set; }

    public long UserId { get; set; }

    /// <summary>The day the people worked.</summary>
    public DateOnly WorkDate { get; set; }

    /// <summary>The moment the foreman sent it — the second date the owner asked to keep.</summary>
    public DateTimeOffset SubmittedAt { get; set; }

    public string Status { get; set; } = string.Empty;

    /// <summary>The report that replaced this one, when it did.</summary>
    public long? SupersededBy { get; set; }

    public DateTimeOffset? CancelledAt { get; set; }

    public long? CancelledBy { get; set; }

    public int PeopleCount { get; set; }

    public long? SourceBotId { get; set; }

    public long? SourceChatId { get; set; }

    public int? SourceMessageId { get; set; }

    /// <summary>Free note; release 1 never writes one (the flow does not ask), part 22's reports may.</summary>
    public string? Note { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary><c>staffing.report_people</c>: the names of one report, in the order they were written.</summary>
public sealed class ReportPersonRow
{
    public long Id { get; set; }

    public long ReportId { get; set; }

    public int Position { get; set; }

    /// <summary>What the foreman wrote. Never validated, never corrected (plan/14 §4).</summary>
    public string NameRaw { get; set; } = string.Empty;

    /// <summary>The same, upper-cased with collapsed spaces, for «як учора» and the reports; never shown.</summary>
    public string NameNormalized { get; set; } = string.Empty;
}
