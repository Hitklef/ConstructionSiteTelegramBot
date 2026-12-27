using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data.Dispatch;
using IBK.Bots.Core.Jobs;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Dispatch;

/// <summary>
/// The dedup table is a week of memory, not an archive (DB_SCHEMA §1.4). It exists so that a redelivered update is
/// recognised, and Telegram does not redeliver anything from last month; keeping the rows for ever would make the
/// primary key of the hottest write in the platform grow without limit and buy nothing.
/// </summary>
public sealed partial class UpdateRetentionJob(UpdateStore store, ISettings settings, IClock clock, ILogger<UpdateRetentionJob> logger) : IJobHandler
{
    public const string RetentionSetting = "tg_updates.retention_days";

    public const int DefaultRetentionDays = 7;

    public string Kind => JobKinds.UpdateRetention;

    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        int days = settings.Resolve<int>(RetentionSetting);
        if (days <= 0)
        {
            days = DefaultRetentionDays;
        }

        int purged = await store.PurgeBeforeAsync(clock.UtcNow.AddDays(-days), cancellationToken);
        if (purged > 0)
        {
            LogPurged(logger, purged, days);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Update trace: {Purged} row(s) older than {Days} day(s) removed")]
    private static partial void LogPurged(ILogger logger, int purged, int days);
}

/// <summary>
/// Finished notifications are kept for a month so that "did he get the reminder?" has an answer, and then dropped.
/// Pending rows are never purged, whatever their age: a message that has not been sent is still owed to somebody.
/// </summary>
public sealed partial class NotificationRetentionJob(NotificationStore store, ISettings settings, IClock clock, ILogger<NotificationRetentionJob> logger) : IJobHandler
{
    public const string RetentionSetting = "notifications.retention_days";

    public const int DefaultRetentionDays = 30;

    public string Kind => JobKinds.NotificationRetention;

    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        int days = settings.Resolve<int>(RetentionSetting);
        if (days <= 0)
        {
            days = DefaultRetentionDays;
        }

        int purged = await store.PurgeBeforeAsync(clock.UtcNow.AddDays(-days), cancellationToken);
        if (purged > 0)
        {
            LogPurged(logger, purged, days);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Outbox: {Purged} finished notification(s) older than {Days} day(s) removed")]
    private static partial void LogPurged(ILogger logger, int purged, int days);
}
