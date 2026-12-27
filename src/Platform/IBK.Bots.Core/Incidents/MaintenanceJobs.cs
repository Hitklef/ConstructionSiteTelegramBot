using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data.Logging;
using IBK.Bots.Core.Jobs;
using IBK.Bots.Core.Localization;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Incidents;

/// <summary>
/// Keeps a week of daily partitions ahead of today (plan/06 §4). A log write must never be the thing that discovers
/// a missing partition, so this runs at start and once a day afterwards.
/// </summary>
public sealed partial class PartitionMaintenanceJob(AppLogStore store, ILogger<PartitionMaintenanceJob> logger) : IJobHandler
{
    /// <summary>How far ahead partitions are kept.</summary>
    public const int DaysAhead = 7;

    public string Kind => JobKinds.LogPartitions;

    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        int created = await store.EnsurePartitionsAsync(DaysAhead, cancellationToken);
        if (created > 0)
        {
            LogCreated(logger, created, DaysAhead);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, EventId = 0, Message = "Log partitions: {Created} day(s) created; {DaysAhead} days are now ready")]
    private static partial void LogCreated(ILogger logger, int created, int daysAhead);
}

/// <summary>
/// Drops the partitions older than <c>log.retention_days</c> (plan/06 §4, DB_SCHEMA §1.7). Retention is a DROP of
/// whole days, which is why it costs nothing and why the log may be kept for half a year without anybody noticing.
/// </summary>
public sealed partial class LogRetentionJob(AppLogStore store, ISettings settings, IClock clock, ILogger<LogRetentionJob> logger) : IJobHandler
{
    public const string RetentionSetting = "log.retention_days";

    /// <summary>What is used when the setting is missing or nonsense; a log with no retention is a full disk.</summary>
    public const int DefaultRetentionDays = 180;

    public string Kind => JobKinds.LogRetention;

    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        int days = settings.Resolve<int>(RetentionSetting);
        if (days <= 0)
        {
            days = DefaultRetentionDays;
        }

        DateOnly before = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime).AddDays(-days);
        IReadOnlyList<string> dropped = await store.DropPartitionsBeforeAsync(before, cancellationToken);
        if (dropped.Count > 0 && logger.IsEnabled(LogLevel.Information))
        {
            string names = string.Join(", ", dropped);
            LogDropped(logger, dropped.Count, days, names);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, EventId = 0, Message = "Log retention: {Count} partition(s) older than {Days} days dropped: {Names}")]
    private static partial void LogDropped(ILogger logger, int count, int days, string names);
}

/// <summary>
/// The line the monitoring group gets once a day (plan/06 §4): how much happened, how much of it was an incident,
/// and which operations people waited longest for. It is the message that makes somebody notice a slow slide.
/// </summary>
public sealed class DailyDigestJob(
    AppLogStore store,
    IMonitoringGroup monitoring,
    IOperationTimer timer,
    ITexts texts,
    ISettings settings,
    IClock clock) : IJobHandler
{
    public const string TimeSetting = "monitoring.digest_time";

    /// <summary>Serilog's <c>Warning</c>: the level at which an event is an incident.</summary>
    public const int IncidentLevel = 3;

    private const int InformationLevel = 2;

    public string Kind => JobKinds.MonitoringDigest;

    /// <summary>
    /// The digest is the one schedule an admin owns: it is the next <c>monitoring.digest_time</c> in Kyiv rather than
    /// the cron, so moving the setting to 19:30 moves tonight's message, without a deployment and without a second
    /// place where the time is written down.
    /// </summary>
    public DateTimeOffset? NextRun(DateTimeOffset after)
    {
        TimeOnly at = settings.Resolve<TimeOnly>(TimeSetting);
        DateOnly today = DateOnly.FromDateTime(Formats.Local(after).DateTime);
        DateTimeOffset tonight = Formats.FromKyiv(today, at);
        return tonight > after ? tonight : Formats.FromKyiv(today.AddDays(1), at);
    }

    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        DateTimeOffset since = clock.UtcNow.AddHours(-24);
        int events = await store.CountAsync(since, InformationLevel, cancellationToken);
        int incidents = await store.CountAsync(since, IncidentLevel, cancellationToken);
        IReadOnlyList<(string? ModuleCode, string? EventCode, int Count)> byEvent =
            await store.CountByEventAsync(since, IncidentLevel, cancellationToken);

        List<string> lines =
        [
            texts.Resolve("monitoring.digest.title", Languages.Default, TimeZoneInfo.ConvertTime(clock.UtcNow, TimeZone).ToString("dd.MM", CultureInfo.InvariantCulture)),
            texts.Resolve("monitoring.digest.events", Languages.Default, events, incidents),
        ];

        if (byEvent.Count == 0)
        {
            lines.Add(texts.Resolve("monitoring.digest.no_incidents", Languages.Default));
        }
        else
        {
            lines.AddRange(byEvent.Select(static entry =>
                $"· {entry.EventCode ?? entry.ModuleCode ?? "?"} ×{entry.Count.ToString(CultureInfo.InvariantCulture)}"));
        }

        string slowest = string.Join(", ", timer.Snapshot().Take(3).Select(static operation =>
            $"{operation.Operation} {operation.P95Ms.ToString("F0", CultureInfo.InvariantCulture)} мс"));
        if (slowest.Length > 0)
        {
            lines.Add(texts.Resolve("monitoring.digest.slowest", Languages.Default, slowest));
        }

        await monitoring.PostAsync(string.Join("\n", lines), cancellationToken);
    }

    private static TimeZoneInfo TimeZone { get; } = MonitoringFormatter.ResolveTimeZone(null);
}

/// <summary>
/// Closes the aggregation windows (plan/06 §4). The aggregator answers the first of twenty identical errors at once
/// and holds the rest; this is what later says "×19 more", and without it that tail is never sent. It is a job rather
/// than a timer so that it has the same story as everything else: a row, a schedule, and a run somebody can look at.
/// </summary>
public sealed class MonitoringFlushJob(MonitoringGroupNotifier monitoring) : IJobHandler
{
    public string Kind => JobKinds.MonitoringFlush;

    public Task RunAsync(JobContext context, CancellationToken cancellationToken) =>
        monitoring.PostDueAsync(cancellationToken);
}
