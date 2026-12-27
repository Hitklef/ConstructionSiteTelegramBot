using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Expenses.Application.Abstractions;
using IBK.Bots.Expenses.Application.Recognition;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Expenses.Infrastructure.Recognition;

/// <summary>
/// <see cref="IExpenseRecognition"/> on the platform (plan/11 §5, plan/13 §4): a photo goes through <see cref="IVision"/>
/// with the receipt profile — library first, the model sees the image only when OCR was weak — and the words go to
/// <see cref="IAi"/> as one of the two tasks. The module never learns what a process or a budget is; it gets items
/// back, or one of three reasons it did not.
/// </summary>
internal sealed partial class ExpenseRecognition(IVision vision, IAi ai, ILogger<ExpenseRecognition> logger) : IExpenseRecognition
{
    public Task<RecognitionOutcome> ReadTextAsync(RecognitionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return RunAsync(RecognitionTask.ParseText, new RecognitionInput(request, [], []), null, cancellationToken);
    }

    public async Task<RecognitionOutcome> ReadPhotoAsync(RecognitionRequest request, string photoPath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(photoPath);

        using VisionResult seen = await vision.AnalyseAsync(new VisionRequest(DocumentProfiles.Receipt, [photoPath], ModuleCodes.Expenses), cancellationToken);
        if (seen.IsRejected)
        {
            LogPhotoRejected(logger, request.SubmissionId, seen.Summary);
            return new RecognitionOutcome.PhotoRejected(seen.RejectionCode!, seen.Summary);
        }

        // The result owns the work folder the model's images live in; it is disposed after the call, not before.
        return await RunAsync(RecognitionTask.ExtractReceipt, new RecognitionInput(request, seen.Pages, seen.ImagesForModel), seen.Summary, cancellationToken);
    }

    private async Task<RecognitionOutcome> RunAsync(RecognitionTask task, RecognitionInput input, string? ocrSummary, CancellationToken cancellationToken)
    {
        RecognitionRequest request = input.Request;
        AiResult<RecognizedExpense> answer = await ai.ExecuteAsync(
            task,
            input,
            new AiCall("submission", request.SubmissionId, request.UserId, request.CorrelationId),
            cancellationToken);

        if (answer.IsSuccess)
        {
            return new RecognitionOutcome.Recognized(answer.Output!, answer.RunId, ocrSummary);
        }

        AppError error = answer.Error ?? new AppError(AiErrors.CliError, ErrorLevel.Error, "the model returned nothing");
        LogFailed(logger, request.SubmissionId, task.Code, error.Code, error.Detail);
        return answer.IsUnavailable
            ? new RecognitionOutcome.Unavailable(error, answer.RunId)
            : new RecognitionOutcome.Failed(error, answer.RunId);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Submission {SubmissionId}: the photo was refused before recognition — {Summary}")]
    private static partial void LogPhotoRejected(ILogger logger, long submissionId, string summary);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Submission {SubmissionId}: {Task} failed with {Code}: {Detail}")]
    private static partial void LogFailed(ILogger logger, long submissionId, string task, string code, string detail);
}
