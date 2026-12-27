using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Data.Jobs;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Jobs;

/// <summary>
/// The nudge that saves a job from waiting for the next tick. Enqueuing something due now sets it; the worker, which
/// is otherwise asleep until the next due time, wakes and looks again. It is a <see cref="SemaphoreSlim"/> rather
/// than a channel because there is nothing to carry: the question the worker asks the database is the same either way.
/// </summary>
public sealed class JobSignal : IDisposable
{
    private readonly SemaphoreSlim _wake = new(0, 1);

    /// <summary>Wakes the worker, if it is not already awake. Never blocks and never throws.</summary>
    public void Set()
    {
        if (_wake.CurrentCount == 0)
        {
            try
            {
                _wake.Release();
            }
            catch (SemaphoreFullException)
            {
                // Two threads raced to wake one worker. One wake-up is all it needed.
            }
        }
    }

    /// <summary>Waits for a nudge or for <paramref name="timeout"/>, whichever comes first.</summary>
    public async Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        try
        {
            await _wake.WaitAsync(timeout, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Shutting down; the caller's loop sees the token.
        }
    }

    public void Dispose() => _wake.Dispose();
}

/// <summary>
/// How anything asks for work to be done later (plan/10 §4). It is deliberately thin: one insert, and a nudge when
/// the job is due now. Everything interesting — who runs it, when it is tried again, what happens when it keeps
/// failing — belongs to the worker, because that is the part that has to be right when nobody is watching.
/// </summary>
public sealed partial class Jobs(JobStore store, JobSignal signal, IClock clock, ILogger<Jobs> logger) : IJobs
{
    public async Task<long> EnqueueAsync(NewJob job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);

        DateTimeOffset now = clock.UtcNow;
        long id = await store.EnqueueAsync(job, now, cancellationToken);
        LogEnqueued(logger, job.Kind, id, job.DueAt ?? now);

        if (job.DueAt is null || job.DueAt <= now)
        {
            signal.Set();
        }

        return id;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Job {Kind} queued as {JobId}, due {DueAt}")]
    private static partial void LogEnqueued(ILogger logger, string kind, long jobId, DateTimeOffset dueAt);
}
