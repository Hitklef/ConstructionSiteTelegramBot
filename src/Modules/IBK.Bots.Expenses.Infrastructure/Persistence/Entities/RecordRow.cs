namespace IBK.Bots.Expenses.Infrastructure.Persistence.Entities;

/// <summary>The vocabulary of <c>expenses.records.status</c>: a record is written or cancelled, never deleted.</summary>
public static class RecordStatuses
{
    public const string Written = "written";

    public const string Cancelled = "cancelled";
}

/// <summary>One expense item as written (DB_SCHEMA §2 <c>records</c>); a submission with three items is three rows.</summary>
public sealed class RecordRow
{
    public long Id { get; set; }

    public long SubmissionId { get; set; }

    public long ObjectId { get; set; }

    public long UserId { get; set; }

    public DateOnly ExpenseDate { get; set; }

    public required string Description { get; set; }

    public long AmountKop { get; set; }

    public string Currency { get; set; } = "UAH";

    public decimal? Qty { get; set; }

    public string? Unit { get; set; }

    public long? UnitPriceKop { get; set; }

    public string? Vendor { get; set; }

    public string? Comment { get; set; }

    public decimal Confidence { get; set; }

    public required string SourceKind { get; set; }

    public required string Status { get; set; }

    public DateTimeOffset WrittenAt { get; set; }

    public DateTimeOffset? CancelledAt { get; set; }

    public long? CancelledBy { get; set; }

    public string? CancelReason { get; set; }
}

/// <summary>
/// The duplicate guard's memory (DB_SCHEMA §2 <c>receipt_index</c>): the same photo, or the same amount from the same
/// vendor on the same day, is recognised by this table rather than by scanning the records. Purged after
/// <c>receipt.duplicate_window_days</c> — the one table of the schema the application may delete from.
/// </summary>
public sealed class ReceiptIndexRow
{
    public long Id { get; set; }

    public long ObjectId { get; set; }

    public string? VendorNormalized { get; set; }

    public long AmountKop { get; set; }

    public DateOnly ExpenseDate { get; set; }

    public string? TgFileUniqueId { get; set; }

    public long RecordId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
