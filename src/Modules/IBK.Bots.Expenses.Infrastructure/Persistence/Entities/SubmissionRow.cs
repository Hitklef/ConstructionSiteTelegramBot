namespace IBK.Bots.Expenses.Infrastructure.Persistence.Entities;

/// <summary>The vocabulary of <c>expenses.submissions.status</c> (DB_SCHEMA §2), and its map onto the nine states a person reads.</summary>
public static class SubmissionStatuses
{
    /// <summary>Accepted, the job not started yet.</summary>
    public const string Received = "received";

    public const string Processing = "processing";

    /// <summary>The card is on the person's screen; nothing is written until ✅.</summary>
    public const string NeedsConfirmation = "needs_confirmation";

    public const string Written = "written";

    public const string Cancelled = "cancelled";

    /// <summary>Recognition failed for a technical reason; the person was told with a code.</summary>
    public const string Failed = "failed";

    /// <summary>The photo could not be read as a receipt; the person was told what to send instead.</summary>
    public const string Unrecognized = "unrecognized";

    public static IReadOnlyList<string> All { get; } = [Received, Processing, NeedsConfirmation, Written, Cancelled, Failed, Unrecognized];

    /// <summary>Whether the submission is still open — a card that may be confirmed, corrected or cancelled.</summary>
    public static bool IsOpen(string status) => status is Received or Processing or NeedsConfirmation;
}

/// <summary>The vocabulary of <c>expenses.submissions.kind</c>.</summary>
public static class SubmissionKinds
{
    public const string Text = "text";

    public const string Photo = "photo";
}

/// <summary>One thing a foreman sent — a line of text or one photo of a receipt (DB_SCHEMA §2 <c>submissions</c>).</summary>
public sealed class SubmissionRow
{
    public long Id { get; set; }

    public long BotId { get; set; }

    public long ChatId { get; set; }

    /// <summary>The Telegram message that carried it; with the bot and the chat, the idempotency key.</summary>
    public long MessageId { get; set; }

    public long UserId { get; set; }

    public long ObjectId { get; set; }

    public required string Kind { get; set; }

    /// <summary>What was typed, or a photo's caption; the clarification answers live in <c>prepared.answers</c>, not here.</summary>
    public string? RawText { get; set; }

    /// <summary>Telegram's file id of the photo, until the job has downloaded it and <see cref="FileId"/> is set.</summary>
    public string? TgFileId { get; set; }

    public string? TgFileUniqueId { get; set; }

    /// <summary>The row of <c>core.files</c> once the photo is in the platform's buffer.</summary>
    public long? FileId { get; set; }

    public required string Status { get; set; }

    public long? AiRunId { get; set; }

    /// <summary>What the vision pipeline said about the photo, for the log and the admin screen.</summary>
    public string? OcrSummary { get; set; }

    /// <summary>The prepared records awaiting ✅, with the question the person still has to answer (JSON).</summary>
    public string? Prepared { get; set; }

    public string? FailureCode { get; set; }

    /// <summary>The message the acknowledgement was sent as and the card is edited into.</summary>
    public int? CardMessageId { get; set; }

    public DateTimeOffset ReceivedAt { get; set; }

    public DateTimeOffset? FinishedAt { get; set; }

    public Guid CorrelationId { get; set; }
}
