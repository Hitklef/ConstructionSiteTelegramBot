using IBK.Bots.Staffing.Domain;

namespace IBK.Bots.Staffing.Application.Abstractions;

/// <summary>The three lives of a report (DB_SCHEMA §3): the one that counts, the one it replaced, the one taken back.</summary>
public static class ReportStatuses
{
    /// <summary>The report for this object and this day; there is at most one, and the database enforces it.</summary>
    public const string Current = "current";

    /// <summary>Replaced by a later report for the same object and day; kept, because who changed what is the audit.</summary>
    public const string Superseded = "superseded";

    /// <summary>Taken back by its author inside the cancel window; the day is open again.</summary>
    public const string Cancelled = "cancelled";

    public static bool IsKnown(string? status) => status is Current or Superseded or Cancelled;
}

/// <summary>One worker on one report (<c>staffing.report_people</c>), in the order the foreman wrote them.</summary>
/// <param name="Position">1-based, so the list reads back exactly as it was sent.</param>
/// <param name="NameRaw">What was written, whitespace collapsed and nothing else.</param>
/// <param name="NameNormalized">The comparison spelling; never shown.</param>
public sealed record ReportPerson(int Position, string NameRaw, string NameNormalized);

/// <summary>
/// Who worked on one object on one day (DB_SCHEMA §3 <c>staffing.reports</c>). Both dates are kept because the owner
/// asked for both: <see cref="WorkDate"/> is the day the work happened and what every report is grouped by,
/// <see cref="SubmittedAt"/> is the moment the foreman sent it, and the difference between them is what
/// «подав учорашній день о 9 ранку» looks like in the audit.
/// </summary>
public sealed record StaffingReport(
    long Id,
    long ObjectId,
    long UserId,
    DateOnly WorkDate,
    DateTimeOffset SubmittedAt,
    string Status,
    long? SupersededBy,
    DateTimeOffset? CancelledAt,
    long? CancelledBy,
    int PeopleCount,
    IReadOnlyList<ReportPerson> People)
{
    public bool IsCurrent => Status == ReportStatuses.Current;

    /// <summary>The people as one line, for the card, the result and «як учора».</summary>
    public string Line => string.Join(", ", People.Select(static person => person.NameRaw));
}

/// <summary>What a finished flow hands the store.</summary>
/// <param name="ObjectId">The object the people worked on.</param>
/// <param name="UserId">The foreman sending it.</param>
/// <param name="WorkDate">The day worked — not necessarily today.</param>
/// <param name="People">At least one, in the order written.</param>
/// <param name="BotId">Which bot took it, for the trail.</param>
/// <param name="ChatId">Which chat it came from.</param>
/// <param name="MessageId">The message that carried the names.</param>
public sealed record NewReport(
    long ObjectId,
    long UserId,
    DateOnly WorkDate,
    IReadOnlyList<PersonName> People,
    long BotId,
    long ChatId,
    int MessageId);

/// <summary>What a submission did: the report now current, and the one it pushed aside (<see langword="null"/> when the day was free).</summary>
public sealed record ReportWrite(StaffingReport Report, StaffingReport? Replaced)
{
    public bool IsReplacement => Replaced is not null;
}

/// <summary>Reports as the module stores and reads them; one table pair, no other business logic.</summary>
public interface IReportStore
{
    /// <summary>
    /// Writes the report and, when the object's day already had one, supersedes it — in one transaction, so the
    /// partial unique index never sees two current rows and a crash in the middle leaves the old one standing.
    /// </summary>
    Task<ReportWrite> SubmitAsync(NewReport report, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task<StaffingReport?> FindAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>The report that counts for this object and day, if there is one.</summary>
    Task<StaffingReport?> CurrentAsync(long objectId, DateOnly workDate, CancellationToken cancellationToken = default);

    /// <summary>
    /// The newest report this person sent for this object <b>before</b> the given day — what «👥 Як учора» offers.
    /// Their own, because the names a foreman writes are his brigade, not the object's.
    /// </summary>
    Task<StaffingReport?> PreviousAsync(long objectId, long userId, DateOnly before, CancellationToken cancellationToken = default);

    /// <summary>Every report this person has for this work day, newest first — what «📋 Мої записи» lists.</summary>
    Task<IReadOnlyList<StaffingReport>> OfDayAsync(long userId, DateOnly workDate, CancellationToken cancellationToken = default);

    /// <summary>Whether this person sent anything at all for this work day — the user-scoped reminder's question.</summary>
    Task<bool> HasAnyAsync(long userId, DateOnly workDate, CancellationToken cancellationToken = default);

    /// <summary>A current report becomes cancelled — never deleted; <see langword="false"/> when it was not current any more.</summary>
    Task<bool> CancelAsync(long id, long byUserId, DateTimeOffset now, CancellationToken cancellationToken = default);
}
