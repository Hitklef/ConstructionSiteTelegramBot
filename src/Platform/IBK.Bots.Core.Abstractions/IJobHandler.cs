namespace IBK.Bots.Core.Abstractions;

/// <summary>
/// A piece of work that outlives the message that asked for it (plan/10 §4): keeping partitions ahead, dropping old
/// logs, posting the daily digest, extracting a receipt. The scheduler owns <b>when</b> — a row in
/// <c>core.scheduled_jobs</c> with a due time, a cron, attempts and a history — and the handler owns <b>what</b>, so
/// a handler is written as if it ran once, on time, alone. The scheduler makes all three true.
/// </summary>
public interface IJobHandler
{
    /// <summary>Stable name of the job, as <c>core.scheduled_jobs.kind</c> spells it; unique across the process.</summary>
    string Kind { get; }

    /// <summary>
    /// Does the work. Throwing is allowed and is the normal way to fail: the scheduler records it, backs off and
    /// tries again, and gives up with one incident after <see cref="JobRetries.MaximumAttempts"/> attempts.
    /// It may run again after a crash mid-run, so it has to be safe to repeat (plan/10 §7).
    /// </summary>
    Task RunAsync(JobContext context, CancellationToken cancellationToken);

    /// <summary>
    /// When this job should next run, for a recurring job whose time is not a fixed cron — the daily digest goes at
    /// <c>monitoring.digest_time</c>, which an admin changes without a deployment. Returning <see langword="null"/>
    /// means "use my cron", which is what almost every job does.
    /// </summary>
    DateTimeOffset? NextRun(DateTimeOffset after) => null;
}

/// <summary>What a running job knows about itself.</summary>
/// <param name="JobId">The row it is; useful in a log line and nowhere else.</param>
/// <param name="Payload">What it was given, as JSON; <see langword="null"/> for the recurring jobs, which need nothing.</param>
/// <param name="CorrelationId">Inherited from the update that asked for the work, so the trail is one trail (plan/06 §4).</param>
/// <param name="Attempt">1 on the first try; a handler that logs it makes a flapping job obvious.</param>
public sealed record JobContext(long JobId, string? Payload, Guid CorrelationId, int Attempt = 1)
{
    /// <summary>A context for a job nobody scheduled — a test, or a handler called directly.</summary>
    public static JobContext None { get; } = new(0, null, Guid.Empty);
}

/// <summary>How often a failing job is tried again, and how long the platform keeps trying (plan/10 §4).</summary>
public static class JobRetries
{
    public const int MaximumAttempts = 5;

    /// <summary>1 minute, then 5, then 30 — and 30 from there on. Long enough to outlast a restart, short enough to notice.</summary>
    public static TimeSpan Backoff(int attempt) => attempt switch
    {
        <= 1 => TimeSpan.FromMinutes(1),
        2 => TimeSpan.FromMinutes(5),
        _ => TimeSpan.FromMinutes(30),
    };
}

/// <summary>
/// How anything asks for work to be done later (plan/10 §4). The one rule worth stating: enqueuing is cheap and
/// happens inside the update that caused it, so a foreman's tap never waits for the work itself.
/// </summary>
public interface IJobs
{
    /// <summary>
    /// Puts a job in the queue and wakes the worker if it is due now. Returns the row's id, or the id of the
    /// <b>open</b> job that already carries the same <see cref="NewJob.DedupeKey"/> — a retried handler cannot ask
    /// twice. A job that has finished, or was given up on, has let its key go, so the same thing may be asked for
    /// again afterwards.
    /// </summary>
    Task<long> EnqueueAsync(NewJob job, CancellationToken cancellationToken = default);
}

/// <summary>A piece of work somebody wants done.</summary>
/// <param name="Kind">Which handler; a kind nobody handles fails the start, not the enqueue.</param>
/// <param name="Payload">What the handler is given, as JSON.</param>
/// <param name="DueAt">When it should run; <see langword="null"/> means now.</param>
/// <param name="ModuleCode">Whose work it is, for the logs and the limits.</param>
/// <param name="DedupeKey">Makes enqueuing idempotent while the job is open; <see langword="null"/> when it cannot be.</param>
/// <param name="CorrelationId">The update this grew out of, so one failure reads as one story.</param>
public sealed record NewJob(
    string Kind,
    string? Payload = null,
    DateTimeOffset? DueAt = null,
    string? ModuleCode = null,
    string? DedupeKey = null,
    Guid CorrelationId = default);
