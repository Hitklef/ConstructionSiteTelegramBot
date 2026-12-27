using System.Diagnostics;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data.Entities;
using IBK.Bots.Core.Data.Jobs;
using IBK.Bots.Core.Data.Startup;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Jobs;

/// <summary>
/// The loop that runs the platform's background work (plan/10 §4). What it guarantees, so that a handler does not
/// have to:
/// <list type="bullet">
/// <item><b>on time</b> — it sleeps until the next job is due rather than polling, and a job enqueued for now wakes
/// it at once, so "due at T" means "running at T", not "running within a second of T";</item>
/// <item><b>once</b> — the claim is the database's decision (<c>FOR UPDATE SKIP LOCKED</c>), so two containers
/// running this loop share the queue instead of fighting over it;</item>
/// <item><b>again, sensibly</b> — a failure is retried at 1, 5 and 30 minutes and gives up after five attempts with
/// one incident carrying a code somebody can quote; a recurring job's failure never stops its schedule;</item>
/// <item><b>never silently</b> — every attempt is a row in <c>job_runs</c>, so "it has been failing since Tuesday"
/// is a question with an answer.</item>
/// </list>
/// A worker killed mid-run leaves its row claimed; <see cref="StaleAfter"/> later another worker takes it back. That
/// is why every handler must be safe to run twice — and why none of them needs to be safe against running twice at
/// <i>once</i>, which the claim already prevents.
/// </summary>
public sealed partial class SchedulerWorker(
    JobStore store,
    IEnumerable<IJobHandler> handlers,
    RecurringJobs recurring,
    MigrationState migrations,
    IIncidentService incidents,
    IOperationTimer timer,
    ISettings settings,
    IClock clock,
    ILogger<SchedulerWorker> logger) : BackgroundService
{
    /// <summary>How many of a claimed batch run at once (part 11); the setting is read at every pass.</summary>
    public const string ParallelismSetting = "jobs.max_parallel";

    /// <summary>How long a claimed job may be held by a worker that has gone away before it is handed back.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(15);

    /// <summary>The longest the loop sleeps when nothing is due; it still wakes for the stale sweep.</summary>
    public static readonly TimeSpan MaximumSleep = TimeSpan.FromMinutes(1);

    /// <summary>How many jobs one pass takes; enough for a burst, small enough that one slow job is one slow job.</summary>
    public const int BatchSize = 20;

    /// <summary>Who this process is, in <c>locked_by</c> — the machine and the process, which is what an operator has.</summary>
    public static string WorkerName { get; } =
        $"{Environment.MachineName}/{Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    private readonly Dictionary<string, IJobHandler> _handlers = handlers.ToDictionary(static handler => handler.Kind, StringComparer.Ordinal);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await migrations.WaitForCompletionAsync(stoppingToken);
            await recurring.RegisterAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan sleep;
            try
            {
                await store.ReleaseStaleAsync(clock.UtcNow - StaleAfter, clock.UtcNow, stoppingToken);
                int ran = await RunDueAsync(stoppingToken);

                // A full batch means there is probably more; anything else means we can wait for the next due time.
                sleep = ran == BatchSize ? TimeSpan.Zero : await SleepAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
#pragma warning disable CA1031 // The loop is a boundary: a database blip must not end the platform's background work.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                LogLoopFailed(logger, exception);
                sleep = MaximumSleep;
            }

            if (sleep > TimeSpan.Zero)
            {
                await recurring.Signal.WaitAsync(sleep, stoppingToken);
            }
        }
    }

    /// <summary>
    /// One pass over the due jobs. Public so a test runs it without waiting for a tick. The batch runs
    /// <c>jobs.max_parallel</c> at a time: the claim made concurrent workers safe from the start, and once vision
    /// jobs of a minute or more exist (part 11), running them one after another would mean a reminder that is "on the
    /// minute" arriving whenever the last photo was done.
    /// </summary>
    public async Task<int> RunDueAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<ClaimedJob> claimed = await store.ClaimAsync(WorkerName, BatchSize, clock.UtcNow, cancellationToken);
        if (claimed.Count == 1)
        {
            await RunAsync(claimed[0], cancellationToken);
        }
        else if (claimed.Count > 1)
        {
            await Parallel.ForEachAsync(
                claimed,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, settings.Resolve<int>(ParallelismSetting)), CancellationToken = cancellationToken },
                RunAsync);
        }

        return claimed.Count;
    }

    /// <summary>One job, from claim to whatever it becomes.</summary>
    private async ValueTask RunAsync(ClaimedJob job, CancellationToken cancellationToken)
    {
        DateTimeOffset started = clock.UtcNow;
        if (!_handlers.TryGetValue(job.Kind, out IJobHandler? handler))
        {
            // The startup check means this can only be a row from a version that had the handler and this one does not.
            LogUnknownKind(logger, job.Kind, job.Id);
            await FailAsync(job, started, $"No handler for the job kind \"{job.Kind}\" in this version.", final: true, cancellationToken);
            return;
        }

        using IDisposable correlation = CorrelationScope.Begin(job.CorrelationId);
        using IDisposable measurement = timer.Track("job." + job.Kind);
        Stopwatch elapsed = Stopwatch.StartNew();
        try
        {
            await handler.RunAsync(new JobContext(job.Id, job.Payload, job.CorrelationId, job.Attempts), cancellationToken);
            await SucceedAsync(job, handler, started, cancellationToken);
            LogRan(logger, job.Kind, job.Id, elapsed.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The host is stopping. The row stays claimed and the stale sweep hands it back after the restart.
            throw;
        }
#pragma warning disable CA1031 // Every failure of a handler is the scheduler's to record, whatever it was.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogFailed(logger, job.Kind, job.Id, job.Attempts, exception);
            await FailAsync(job, started, exception.Message, job.Attempts >= job.MaxAttempts, cancellationToken, exception);
        }
    }

    /// <summary>A job that worked: done, or scheduled again if it repeats.</summary>
    private async Task SucceedAsync(ClaimedJob job, IJobHandler handler, DateTimeOffset started, CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.UtcNow;
        await store.RecordRunAsync(job.Id, job.Attempts, started, now, JobStatuses.Done, null, cancellationToken);

        if (NextRun(job, handler, now) is { } next)
        {
            // A recurring job's attempts start again from zero: last night's failure is not this morning's business.
            await store.FinishAsync(job.Id, JobStatuses.Scheduled, next, null, resetAttempts: true, now, cancellationToken);
            return;
        }

        await store.FinishAsync(job.Id, JobStatuses.Done, now, null, resetAttempts: false, now, cancellationToken);
    }

    /// <summary>
    /// A job that threw. It comes back at 1, 5 then 30 minutes; after the last attempt it becomes <c>error</c> with
    /// one incident — except a recurring job, which is put back on its schedule instead, because a nightly purge that
    /// failed tonight still has to run tomorrow.
    /// </summary>
    private async Task FailAsync(
        ClaimedJob job,
        DateTimeOffset started,
        string error,
        bool final,
        CancellationToken cancellationToken,
        Exception? exception = null)
    {
        DateTimeOffset now = clock.UtcNow;
        await store.RecordRunAsync(job.Id, job.Attempts, started, now, JobStatuses.Error, error, cancellationToken);

        if (!final)
        {
            await store.FinishAsync(job.Id, JobStatuses.Scheduled, now + JobRetries.Backoff(job.Attempts), error, resetAttempts: false, now, cancellationToken);
            return;
        }

        await incidents.RecordAsync(
            new AppError(CoreEvents.JobFailed, ErrorLevel.Error, $"{job.Kind} (#{job.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)}): {error}") { Cause = exception },
            new IncidentContext(ModuleCode: job.ModuleCode ?? ModuleCodes.Core, CorrelationId: job.CorrelationId),
            cancellationToken);

        if (NextRun(job, _handlers.GetValueOrDefault(job.Kind), now) is { } next)
        {
            await store.FinishAsync(job.Id, JobStatuses.Scheduled, next, error, resetAttempts: true, now, cancellationToken);
            return;
        }

        await store.FinishAsync(job.Id, JobStatuses.Error, now, error, resetAttempts: false, now, cancellationToken);
    }

    /// <summary>When a repeating job is next due: what its handler says, or what its cron says, or never.</summary>
    private static DateTimeOffset? NextRun(ClaimedJob job, IJobHandler? handler, DateTimeOffset now)
    {
        if (job.Cron is null)
        {
            return null;
        }

        if (handler?.NextRun(now) is { } chosen)
        {
            return chosen;
        }

        return Cron.TryParse(job.Cron, out Cron? cron) ? cron!.Next(now) : now.AddMinutes(1);
    }

    /// <summary>How long to sleep: until the next job is due, capped, and never longer than the stale sweep needs.</summary>
    private async Task<TimeSpan> SleepAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset? next = await store.NextDueAsync(cancellationToken);
        if (next is not { } due)
        {
            return MaximumSleep;
        }

        TimeSpan wait = due - clock.UtcNow;
        return wait <= TimeSpan.Zero ? TimeSpan.Zero : wait > MaximumSleep ? MaximumSleep : wait;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Job {Kind} (#{JobId}) finished in {ElapsedMs} ms")]
    private static partial void LogRan(ILogger logger, string kind, long jobId, long elapsedMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Job {Kind} (#{JobId}) failed on attempt {Attempt}")]
    private static partial void LogFailed(ILogger logger, string kind, long jobId, int attempt, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Job {Kind} (#{JobId}) has no handler in this version and was stopped")]
    private static partial void LogUnknownKind(ILogger logger, string kind, long jobId);

    [LoggerMessage(Level = LogLevel.Error, Message = "The scheduler loop failed; it will try again")]
    private static partial void LogLoopFailed(ILogger logger, Exception exception);
}
