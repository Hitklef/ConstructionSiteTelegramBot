using IBK.Bots.Core.Abstractions;
using IBK.Bots.Expenses.Application.Prepared;
using IBK.Bots.Expenses.Application.Recognition;

namespace IBK.Bots.Expenses.Application.Abstractions;

/// <summary>What the model is told about one submission (plan/13 §4): the words, the language, and what went before.</summary>
/// <param name="SubmissionId">For the ledger row (<c>ai_runs.subject_id</c>).</param>
/// <param name="UserId">Who sent it.</param>
/// <param name="CorrelationId">The update's correlation id, carried into the run.</param>
/// <param name="Language">The person's language; the model writes its question in it.</param>
/// <param name="Text">What was typed, or a photo's caption.</param>
/// <param name="ReceivedOn">The day it arrived (Kyiv); the fallback for a missing date.</param>
/// <param name="Prior">What was recognised before and what the person answered — a re-run applies the answers.</param>
public sealed record RecognitionRequest(
    long SubmissionId,
    long UserId,
    Guid CorrelationId,
    string Language,
    string? Text,
    DateOnly ReceivedOn,
    PreparedSubmission? Prior = null);

/// <summary>What came out of a recognition: exactly one of the four.</summary>
public abstract record RecognitionOutcome
{
    private RecognitionOutcome()
    {
    }

    /// <summary>The model answered; <paramref name="OcrSummary"/> is what the vision pipeline said about the photo, for the log.</summary>
    public sealed record Recognized(RecognizedExpense Expense, long? AiRunId, string? OcrSummary) : RecognitionOutcome;

    /// <summary>The photo was refused before anything was spent: too dark, blurred, too large (<paramref name="Code"/> is the vision code).</summary>
    public sealed record PhotoRejected(string Code, string Detail) : RecognitionOutcome;

    /// <summary>The model is not available — runtime down, budget spent, breaker open; the person is told the office will enter it.</summary>
    public sealed record Unavailable(AppError Error, long? AiRunId) : RecognitionOutcome;

    /// <summary>The model ran and failed — timeout, an unreadable answer; an incident with a code.</summary>
    public sealed record Failed(AppError Error, long? AiRunId) : RecognitionOutcome;
}

/// <summary>The module's one door to the platform's vision and AI (plan/11): text in, items out; a photo in, items out.</summary>
public interface IExpenseRecognition
{
    Task<RecognitionOutcome> ReadTextAsync(RecognitionRequest request, CancellationToken cancellationToken = default);

    /// <summary>The photo at <paramref name="photoPath"/> through the receipt profile of the vision pipeline, then the model when needed.</summary>
    Task<RecognitionOutcome> ReadPhotoAsync(RecognitionRequest request, string photoPath, CancellationToken cancellationToken = default);
}
