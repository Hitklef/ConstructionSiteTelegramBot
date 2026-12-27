using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Expenses.Application.Abstractions;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Expenses.Infrastructure.Submissions;

/// <summary>
/// <c>expenses.process_submission</c> (plan/10 §4, plan/13 §5): one submission through recognition, behind the
/// platform's heavy-operation gate — two at a time for the module, whatever the queue holds. A failure that may pass
/// is thrown, so the scheduler's 1 → 5 → 30 minute policy is the retry; the service closes the row on the last one.
/// </summary>
internal sealed partial class SubmissionJob(SubmissionService submissions, IHeavyOpGate gate, ILogger<SubmissionJob> logger) : IJobHandler
{
    /// <summary>How long a job waits between two attempts to take a slot of the gate.</summary>
    public static readonly TimeSpan GateRetryDelay = TimeSpan.FromSeconds(2);

    public string Kind => ExpensesJobs.ProcessSubmission;

    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (SubmissionService.ReadPayload(context.Payload) is not { } submissionId)
        {
            LogBadPayload(logger, context.JobId);
            return;
        }

        using IDisposable slot = await SlotAsync(cancellationToken);
        await submissions.ProcessAsync(submissionId, context.Attempt, cancellationToken);
    }

    /// <summary>The platform's own background work takes a slot like everybody else and has no per-person cap.</summary>
    private async Task<IDisposable> SlotAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            if (await gate.TryAcquireAsync(ModuleCodes.Expenses, HeavyOpCallers.Platform, cancellationToken) is { } slot)
            {
                return slot;
            }

            await Task.Delay(GateRetryDelay, cancellationToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Job {JobId} of expenses.process_submission carries no submission id; nothing to do")]
    private static partial void LogBadPayload(ILogger logger, long jobId);
}

/// <summary>
/// <c>expenses.receipt_index_purge</c> (plan/10 §4): the duplicate guard forgets rows older than
/// <c>receipt.duplicate_window_days</c>. Nightly; the one delete this module performs, on the one table built for it.
/// </summary>
internal sealed partial class ReceiptIndexPurgeJob(IReceiptIndex index, ISettings settings, IClock clock, ILogger<ReceiptIndexPurgeJob> logger) : IJobHandler
{
    public const string WindowSetting = "receipt.duplicate_window_days";

    public string Kind => ExpensesJobs.ReceiptIndexPurge;

    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        int days = settings.Resolve<int>(WindowSetting);
        int purged = await index.PurgeBeforeAsync(clock.UtcNow.AddDays(-(days > 0 ? days : 60)), cancellationToken);
        LogPurged(logger, purged, days);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Receipt index: {Purged} row(s) older than {Days} days forgotten")]
    private static partial void LogPurged(ILogger logger, int purged, int days);
}
