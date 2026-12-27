using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data.Jobs;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Jobs;

/// <summary>
/// Keeps the queue a queue (plan/10 §4). Finished one-off jobs and the run history behind them are worth a few weeks
/// — long enough to answer "has this been failing since Tuesday?" and short enough that the table a worker claims from
/// every minute stays small. Recurring rows are never purged whatever their age: their row <i>is</i> the schedule.
/// </summary>
public sealed partial class JobsPurgeJob(JobStore store, ISettings settings, IClock clock, ILogger<JobsPurgeJob> logger) : IJobHandler
{
    public const string RetentionSetting = "jobs.retention_days";

    /// <summary>What is used when the setting is missing or nonsense.</summary>
    public const int DefaultRetentionDays = 30;

    public string Kind => JobKinds.JobsPurge;

    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        int days = settings.Resolve<int>(RetentionSetting);
        if (days <= 0)
        {
            days = DefaultRetentionDays;
        }

        DateTimeOffset before = clock.UtcNow.AddDays(-days);
        int jobs = await store.PurgeBeforeAsync(before, cancellationToken);
        int runs = await store.PurgeRunsBeforeAsync(before, cancellationToken);
        if (jobs > 0 || runs > 0)
        {
            LogPurged(logger, jobs, runs, days);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Jobs: {Jobs} finished job(s) and {Runs} run(s) older than {Days} day(s) removed")]
    private static partial void LogPurged(ILogger logger, int jobs, int runs, int days);
}
