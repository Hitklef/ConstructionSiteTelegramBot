using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Data.Jobs;
using IBK.Bots.Core.Modules;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Jobs;

/// <summary>
/// The rows behind the schedules (plan/10 §4). A recurring job is not a timer in a process — it is one row per kind,
/// keyed by that kind, so however many containers start and whatever order they start in there is exactly one of it,
/// and a deployment that changes a cron changes the row rather than adding a second job.
/// <para>
/// It is also where the platform refuses to start over a job kind nobody handles. That check is worth the startup
/// failure it can cause: the alternative is a row that is claimed every minute, fails, retries and gives up — a
/// scheduler quietly doing nothing, which is the hardest kind of broken to notice.
/// </para>
/// </summary>
public sealed partial class RecurringJobs(
    JobStore store,
    ModuleRegistry modules,
    IEnumerable<IJobHandler> handlers,
    JobSignal signal,
    IClock clock,
    ILogger<RecurringJobs> logger)
{
    /// <summary>What the worker waits on between passes; enqueuing something due now wakes it.</summary>
    public JobSignal Signal => signal;

    /// <summary>Everything this binary schedules for itself: the platform's own, then every module's.</summary>
    public IReadOnlyList<JobDefinition> All =>
        [.. JobKinds.Recurring, .. modules.All.SelectMany(static module => module.RecurringJobs)];

    /// <summary>
    /// Refuses to continue when a kind has no handler, or a cron cannot be read. Called by the Host's start sequence
    /// before anything can enqueue, so the failure is a start-up sentence rather than a night of silent retries.
    /// </summary>
    public void Verify()
    {
        HashSet<string> known = [.. handlers.Select(static handler => handler.Kind)];
        foreach (JobDefinition definition in All)
        {
            if (!known.Contains(definition.Kind))
            {
                throw new InvalidOperationException(
                    $"The job kind \"{definition.Kind}\" is scheduled by {definition.ModuleCode} but no IJobHandler answers to it.");
            }

            if (!Cron.TryParse(definition.Cron, out _))
            {
                throw new InvalidOperationException(
                    $"The job kind \"{definition.Kind}\" has the cron \"{definition.Cron}\", which is not five readable fields.");
            }
        }

        // Two handlers of one kind would make "which one ran?" unanswerable.
        foreach (IGrouping<string, IJobHandler> duplicate in handlers.GroupBy(static handler => handler.Kind, StringComparer.Ordinal).Where(static group => group.Count() > 1))
        {
            throw new InvalidOperationException(
                $"The job kind \"{duplicate.Key}\" is handled by {string.Join(" and ", duplicate.Select(static handler => handler.GetType().Name))}; it belongs to one of them.");
        }
    }

    /// <summary>Writes or refreshes the row of every recurring job, and sets its next due time from its schedule.</summary>
    public async Task RegisterAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.UtcNow;
        Dictionary<string, IJobHandler> known = handlers.ToDictionary(static handler => handler.Kind, StringComparer.Ordinal);

        foreach (JobDefinition definition in All)
        {
            DateTimeOffset due = Next(definition, known.GetValueOrDefault(definition.Kind), now);
            await store.UpsertRecurringAsync(
                definition.Kind,
                definition.ModuleCode == ModuleCodes.Core ? ModuleCodes.Core : definition.ModuleCode,
                definition.Cron,
                definition.Payload,
                due,
                now,
                cancellationToken);
        }

        LogRegistered(logger, All.Count);
        signal.Set();
    }

    /// <summary>
    /// When a definition is <b>first</b> due. A job that breaks something by being late runs now; a handler that
    /// owns its own time wins next (the digest moves with <c>monitoring.digest_time</c>); otherwise it is the cron.
    /// A row that is already there keeps its own due time — the upsert does not touch it — so a restart does not
    /// push every schedule forward, and nothing but a genuinely new kind ever runs because of a deployment.
    /// </summary>
    private static DateTimeOffset Next(JobDefinition definition, IJobHandler? handler, DateTimeOffset now)
    {
        // A kind the database has never seen and that breaks something by being late is due now. An existing row
        // keeps its own due time whatever this returns — the upsert does not touch it — so this is only ever the
        // answer to "when is the first one?".
        if (definition.RunAtStart)
        {
            return now;
        }

        if (handler?.NextRun(now) is { } chosen)
        {
            return chosen;
        }

        return Cron.Parse(definition.Cron).Next(now);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Scheduler: {Count} recurring job(s) registered")]
    private static partial void LogRegistered(ILogger logger, int count);
}
