using IBK.Bots.Expenses.Application.Prepared;

namespace IBK.Bots.Expenses.Application.Abstractions;

/// <summary>One row of <c>expenses.submissions</c> as the module reads it (DB_SCHEMA §2).</summary>
public sealed record Submission(
    long Id,
    long BotId,
    long ChatId,
    long MessageId,
    long UserId,
    long ObjectId,
    string Kind,
    string? RawText,
    string? TgFileId,
    string? TgFileUniqueId,
    long? FileId,
    string Status,
    long? AiRunId,
    string? OcrSummary,
    PreparedSubmission? Prepared,
    string? FailureCode,
    int? CardMessageId,
    DateTimeOffset ReceivedAt,
    DateTimeOffset? FinishedAt,
    Guid CorrelationId)
{
    public bool IsPhoto => Kind == "photo";
}

/// <summary>What the flow knows when a person sends something; the row is made from it.</summary>
public sealed record NewSubmission(
    long BotId,
    long ChatId,
    long MessageId,
    long UserId,
    long ObjectId,
    string Kind,
    string? RawText,
    string? TgFileId,
    string? TgFileUniqueId,
    Guid CorrelationId);

/// <summary>The submissions table; every method is one statement, none of them deletes.</summary>
public interface ISubmissionStore
{
    /// <summary>
    /// Inserts the row, or returns the one the same Telegram message already made — the unique index on
    /// (bot, chat, message) is what makes a repeated message harmless.
    /// </summary>
    Task<(Submission Submission, bool IsNew)> CreateAsync(NewSubmission submission, DateTimeOffset now, CancellationToken cancellationToken = default);

    Task<Submission?> FindAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>Remembers the message the acknowledgement went out as — the one the card is edited into.</summary>
    Task SetCardAsync(long id, int messageId, CancellationToken cancellationToken = default);

    /// <summary>The photo is in the platform's buffer now.</summary>
    Task SetFileAsync(long id, long fileId, CancellationToken cancellationToken = default);

    /// <summary>Claims an open submission for the job; <see langword="false"/> when it is no longer open.</summary>
    Task<bool> MarkProcessingAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>
    /// The recognition's outcome: the prepared records (or the question) and the row the model wrote in <c>ai_runs</c>.
    /// Written only while the submission is open; <see langword="false"/> when the person closed it meanwhile — ❌
    /// pressed while the model was still reading (until 2026-10-02 the result overwrote the cancel, and with the card
    /// policy off the records were written after it).
    /// </summary>
    Task<bool> SavePreparedAsync(long id, PreparedSubmission prepared, long? aiRunId, string? ocrSummary, string status, CancellationToken cancellationToken = default);

    /// <summary>Closes an open submission as cancelled, failed or unrecognised; <see langword="false"/> when it was already closed.</summary>
    Task<bool> FinishAsync(long id, string status, string? failureCode, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>Another photo for the same submission: the old file is forgotten, the row is open again. Only an open submission takes one; <see langword="false"/> otherwise.</summary>
    Task<bool> ReplacePhotoAsync(long id, string tgFileId, string tgFileUniqueId, string? caption, CancellationToken cancellationToken = default);

    /// <summary>The person's submissions still open (received, processing, needs confirmation) since a moment, newest first.</summary>
    Task<IReadOnlyList<Submission>> OpenSinceAsync(long userId, DateTimeOffset since, CancellationToken cancellationToken = default);

    /// <summary>Whether a submission of this photo is still open — received, being read, or waiting for its ✅ (the second copy of a photo is refused before any work, plan/13 §4).</summary>
    Task<bool> HasOpenPhotoAsync(string tgFileUniqueId, CancellationToken cancellationToken = default);
}
