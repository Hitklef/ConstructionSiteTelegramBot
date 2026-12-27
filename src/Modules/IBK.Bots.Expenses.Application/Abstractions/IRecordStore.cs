using IBK.Bots.Expenses.Application.Prepared;

namespace IBK.Bots.Expenses.Application.Abstractions;

/// <summary>One row of <c>expenses.records</c> (DB_SCHEMA §2) — one expense item, written or cancelled.</summary>
public sealed record ExpenseRecord(
    long Id,
    long SubmissionId,
    long ObjectId,
    long UserId,
    DateOnly ExpenseDate,
    string Description,
    long AmountKop,
    string Currency,
    string? Vendor,
    decimal Confidence,
    string SourceKind,
    string Status,
    DateTimeOffset WrittenAt,
    DateTimeOffset? CancelledAt,
    long? CancelledBy)
{
    public bool IsWritten => Status == "written";
}

/// <summary>The records table and the duplicate guard's rows that are written with it.</summary>
public interface IRecordStore
{
    /// <summary>
    /// Writes the prepared items as records, closes the submission as written and remembers each record in the
    /// receipt index — in one transaction, so a crash between them leaves nothing half-written (plan/13 §4).
    /// Returns the records; an empty list when the submission was no longer open (somebody was faster).
    /// </summary>
    Task<IReadOnlyList<ExpenseRecord>> WriteAsync(Submission submission, PreparedSubmission prepared, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task<ExpenseRecord?> FindAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>The person's records written inside a window of time, newest first.</summary>
    Task<IReadOnlyList<ExpenseRecord>> WrittenBetweenAsync(long userId, DateTimeOffset since, DateTimeOffset until, CancellationToken cancellationToken = default);

    /// <summary>Every record of one submission, in the order written.</summary>
    Task<IReadOnlyList<ExpenseRecord>> OfSubmissionAsync(long submissionId, CancellationToken cancellationToken = default);

    /// <summary>A written record becomes cancelled — never deleted; <see langword="false"/> when it was not written any more.</summary>
    Task<bool> CancelAsync(long id, long byUserId, string? reason, DateTimeOffset now, CancellationToken cancellationToken = default);
}

/// <summary>The duplicate guard (DB_SCHEMA §2 <c>receipt_index</c>): same photo, or same amount from the same vendor on the same day.</summary>
public interface IReceiptIndex
{
    /// <summary>The record the same Telegram photo was written as, if any.</summary>
    Task<long?> FindByPhotoAsync(string tgFileUniqueId, CancellationToken cancellationToken = default);

    /// <summary>Whether a record with this amount, this vendor and this day exists for the object already.</summary>
    Task<bool> HasSimilarAsync(long objectId, long amountKop, string? vendorNormalized, DateOnly day, CancellationToken cancellationToken = default);

    /// <summary>Forgets rows older than the cutoff (<c>receipt.duplicate_window_days</c>); returns how many.</summary>
    Task<int> PurgeBeforeAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default);
}
