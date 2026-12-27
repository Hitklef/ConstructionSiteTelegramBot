using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Core.MasterData;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Incidents;

/// <summary>
/// Sends to the monitoring group (plan/06 §4): the chat id comes from the setting <c>monitoring.chat_id</c> (seeded
/// from the bot's configuration), the noise floor from <c>monitoring.level</c>, and repeats are folded by the
/// aggregator. Sending is best-effort by design — this is the path that reports failures, so it may not create one.
/// Part 07 put the outbox behind it: a monitoring line is queued like everything else, so it is retried, spaced and
/// kept after a restart. The direct send stays as the fallback for the one case the outbox cannot serve — a failure
/// raised before the database is ready, or by the database itself — because a monitoring group that goes quiet
/// exactly when the platform is in trouble is worse than one that occasionally sends out of order.
/// </summary>
public sealed partial class MonitoringGroupNotifier(
    IBotSender sender,
    INotifications outbox,
    BotRegistry registry,
    IBotInstanceCatalog bots,
    ISettings settings,
    IUserDirectory users,
    MonitoringFormatter formatter,
    MonitoringAggregator aggregator,
    ILogger<MonitoringGroupNotifier> logger) : IMonitoringGroup
{
    /// <summary>Levels of <c>monitoring.level</c>: what reaches the group.</summary>
    public const string Errors = "errors";
    public const string Standard = "standard";
    public const string Verbose = "verbose";

    /// <summary>
    /// The setting that sends 🔴 lines to every administrator's own chat as well (NOTIFICATIONS §7, plan/23 §4):
    /// off by default, because the group is where errors belong and a phone that buzzes for each one is a phone
    /// that gets muted.
    /// </summary>
    public const string AdminDirectErrorsSetting = "notify.admin_direct_errors";

    public async Task PostAsync(MonitoringMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (!Passes(message.Definition))
        {
            return;
        }

        if (!aggregator.ShouldSendNow(message))
        {
            return;
        }

        string text = formatter.Format(message);
        await SendAsync(text, cancellationToken);

        // The same line, to each administrator privately, when the setting asks for it and the line is red. It goes
        // through the outbox only: an administrator's chat is never worth a direct send during the start sequence.
        if (message.Definition.Level >= Abstractions.ErrorLevel.Error && settings.Resolve<bool>(AdminDirectErrorsSetting))
        {
            await SendToAdminsAsync(text, cancellationToken);
        }
    }

    public Task PostAsync(string text, CancellationToken cancellationToken = default) => SendAsync(text, cancellationToken);

    /// <summary>Sends the "and it happened ×N more times" lines of the windows that just closed.</summary>
    public async Task PostDueAsync(CancellationToken cancellationToken = default)
    {
        foreach ((MonitoringMessage message, int repeated) in aggregator.Due())
        {
            await SendAsync(formatter.Format(message, repeated), cancellationToken);
        }
    }

    /// <summary>The group the platform reports to, or <see langword="null"/> when nobody configured one.</summary>
    public long? ChatId =>
        settings.Resolve<long?>(SettingsCatalogue.MonitoringChatId) is { } id and not 0 and not BotInstanceOptions.MonitoringChatIdNotYet
            ? id
            : null;

    private bool Passes(EventDefinition definition)
    {
        string level = settings.ResolveRaw("monitoring.level") ?? Standard;
        return level switch
        {
            Errors => definition.Level >= Abstractions.ErrorLevel.Error,
            Verbose => true,
            _ => definition.IsIncident || definition.Level >= Abstractions.ErrorLevel.Info,
        };
    }

    private async Task SendToAdminsAsync(string text, CancellationToken cancellationToken)
    {
        if (Instance() is not { } instance || !registry.IsLoaded || registry.Find(instance) is null)
        {
            return;
        }

        foreach (UserInfo admin in users.WithRole(RoleCodes.Admin).Where(static admin => admin is { TelegramUserId: not null, BotBlockedAt: null }))
        {
            try
            {
                await outbox.EnqueueAsync(
                    new Notification { Bot = instance, Kind = NotificationKinds.Monitoring, ChatId = admin.TelegramUserId!.Value, Message = new OutgoingMessage(text) },
                    cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Reporting a failure must never become one; the group had its copy already.
                LogAdminFailed(logger, admin.Id, exception);
            }
        }
    }

    /// <summary>The bot the platform reports through: the first enabled instance, or the first one there is.</summary>
    private string? Instance()
    {
        string instance = bots.Names.FirstOrDefault(name => bots.Resolve(name).Enabled)
            ?? (bots.Names.Count > 0 ? bots.Names[0] : null)
            ?? string.Empty;
        return instance.Length == 0 ? null : instance;
    }

    private async Task SendAsync(string text, CancellationToken cancellationToken)
    {
        if (ChatId is not { } chatId || Instance() is not { } instance)
        {
            return;
        }

        try
        {
            OutgoingMessage message = new(text);
            if (registry.IsLoaded && registry.Find(instance) is not null)
            {
                await outbox.EnqueueAsync(
                    new Notification { Bot = instance, Kind = NotificationKinds.Monitoring, ChatId = chatId, Message = message },
                    cancellationToken);
                return;
            }

            // Before the registry is loaded there is no row to queue against: this is the start sequence, and a
            // failure here is exactly the kind the group most needs to hear about.
            if (!(await sender.SendNowAsync(instance, chatId, message, cancellationToken)).IsSent)
            {
                LogNotDelivered(logger, chatId);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Reporting a failure must never become one.
            LogFailed(logger, chatId, exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "The monitoring group {ChatId} did not accept a message")]
    private static partial void LogNotDelivered(ILogger logger, long chatId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Sending to the monitoring group {ChatId} failed")]
    private static partial void LogFailed(ILogger logger, long chatId, Exception exception);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Queuing a red line for administrator {UserId} failed")]
    private static partial void LogAdminFailed(ILogger logger, long userId, Exception exception);
}
