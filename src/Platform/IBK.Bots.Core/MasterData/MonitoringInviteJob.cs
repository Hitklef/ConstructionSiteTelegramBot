using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Jobs;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.MasterData;

/// <summary>
/// Sends a new administrator their way into the monitoring group (plan/18 §4). A bot cannot add anybody to a group,
/// so what it can do is make a single-use link and hand it over — which is why this is a message and not an action.
/// <para>
/// It is a job rather than something <see cref="IUserAdministration"/> does inline, for three reasons that are all
/// the same reason: a Telegram call inside a database write is a database write that can hang; the person may not
/// have started the bot yet, in which case there is nobody to send to and the right answer is to do nothing and be
/// asked again after they bind; and a link that failed to send should be retried, which is what the scheduler is.
/// </para>
/// </summary>
internal sealed partial class MonitoringInviteJob(
    IUserDirectory users,
    ITelegramTransports transports,
    IBotInstanceCatalog bots,
    IBotSender sender,
    ITexts texts,
    IClock clock,
    ILogger<MonitoringInviteJob> logger) : IJobHandler
{
    public string Kind => JobKinds.MonitoringInvite;

    /// <summary>How long a group link lives; the same week an invitation to the bot lives (plan/18 §4).</summary>
    private static TimeSpan Lifetime { get; } = TimeSpan.FromDays(7);

    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (!long.TryParse(context.Payload, NumberStyles.Integer, CultureInfo.InvariantCulture, out long userId))
        {
            return;
        }

        UserInfo? person = users.All().FirstOrDefault(candidate => candidate.Id == userId);
        if (person is null || !person.IsAdmin || !person.IsActive)
        {
            // The role was taken away again, or the row is gone. Nothing to do and nothing wrong.
            return;
        }

        if (person.TelegramUserId is null)
        {
            // They have not started the bot yet. Onboarding asks for this job again the moment they do, so the
            // invitation arrives as their first message rather than being lost (plan/18 §4).
            return;
        }

        foreach (string name in transports.Names)
        {
            // No group yet (the placeholder of the first start) is not a failure: the invitation waits for the id.
            if (bots.Resolve(name) is not { HasMonitoringChat: true } instance || transports.Find(name) is not { } transport)
            {
                continue;
            }

            long monitoring = instance.MonitoringChatId;

            string? link = await transport
                .CreateInviteLinkAsync(monitoring, clock.UtcNow + Lifetime, cancellationToken)
                .ConfigureAwait(false);
            if (link is null)
            {
                // Telegram refused — most often because the bot is not an administrator of that group. Worth an
                // administrator's attention, and worth a retry, so the job fails rather than pretending.
                LogNoLink(logger, name, monitoring);
                throw new InvalidOperationException(
                    $"Telegram would not make an invite link to the monitoring group of bot \"{name}\"; the bot needs to be an administrator of it with the right to invite.");
            }

            await sender.SendNowAsync(
                name,
                person.TelegramUserId.Value,
                new OutgoingMessage(texts.Resolve("monitoring.invite", person.Language, link)) { LinkPreview = false },
                cancellationToken)
                .ConfigureAwait(false);
            LogSent(logger, person.Id, name);
            return;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Monitoring group link sent to administrator {UserId} on bot {Bot}")]
    private static partial void LogSent(ILogger logger, long userId, string bot);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Bot {Bot} could not make an invite link to monitoring chat {ChatId}")]
    private static partial void LogNoLink(ILogger logger, string bot, long chatId);
}
