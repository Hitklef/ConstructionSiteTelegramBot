using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Modules;
using IBK.Bots.Office.Application.Abstractions;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Office.Infrastructure;

/// <summary>
/// <c>office.digest</c> (plan/17 §4): one line a day to everybody of the role — what went through, what did not,
/// and what is still waiting. It is sent through the outbox like every other unsolicited message, and it is sent
/// even when the numbers are zeros, because "нічого не чекає" is the most useful thing the office can read at the
/// end of a day; a digest that appears only when there is bad news teaches people to dread it.
/// </summary>
internal sealed partial class OfficeDigestJob(
    IPendingDecisions queue,
    OfficeCards cards,
    MainMenuComposer menu,
    IBotInstanceCatalog instances,
    IUserDirectory users,
    INotifications outbox,
    ISettings settings,
    ITexts texts,
    IClock clock,
    IIncidentService incidents,
    ILogger<OfficeDigestJob> logger) : IJobHandler
{
    /// <summary>plan/05 §4: the same key the monitoring digest uses, so one setting moves both.</summary>
    public const string TimeSetting = "monitoring.digest_time";

    public string Kind => OfficeJobs.Digest;

    /// <summary>The time an admin set, not a cron of our own: one setting moves both digests (plan/05 §4).</summary>
    public DateTimeOffset? NextRun(DateTimeOffset after)
    {
        TimeOnly at = settings.Resolve<TimeOnly>(TimeSetting);
        DateOnly today = DateOnly.FromDateTime(Formats.Local(after).DateTime);
        DateTimeOffset tonight = Formats.FromKyiv(today, at);
        return tonight > after ? tonight : Formats.FromKyiv(today.AddDays(1), at);
    }

    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        DateOnly today = Formats.Today(clock);
        QueueTally tally = await queue.TallyAsync(RoleCodes.Office, today, cancellationToken);
        int sent = 0;

        foreach (UserInfo person in users.WithRole(RoleCodes.Office).Where(static person => person.CanWork))
        {
            if (Bot(person) is not { } bot)
            {
                continue;
            }

            await outbox.EnqueueAsync(
                new Notification
                {
                    Bot = bot,
                    Kind = NotificationKinds.Digest,
                    ModuleCode = ModuleCodes.Office,
                    RecipientUserId = person.Id,
                    Message = new OutgoingMessage(
                        texts.Resolve("office.digest.what", person.Language, Formats.Day(today))
                        + "\n"
                        + cards.Tally(tally, person.Language)),
                    DedupeKey = string.Create(
                        System.Globalization.CultureInfo.InvariantCulture,
                        $"office:digest:{today:yyyy-MM-dd}:{person.Id}"),
                },
                cancellationToken);
            sent++;
        }

        LogSent(logger, sent, tally.Approved, tally.Rejected, tally.Open);

        // The one line a day that says the digest went out (the event was catalogued and never raised until 2026-10-02).
        if (sent > 0)
        {
            await incidents.RecordAsync(
                new AppError(OfficeEvents.Digest, ErrorLevel.Info, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"sent to {sent} office user(s): {tally.Approved} approved, {tally.Rejected} rejected, {tally.Open} waiting")),
                new IncidentContext(ModuleCodes.Office),
                cancellationToken);
        }
    }

    /// <summary>Which bot exposes this module to this person; none means they simply do not get it.</summary>
    private string? Bot(UserInfo person) =>
        instances.Names.FirstOrDefault(name =>
            instances.Resolve(name).Enabled
            && menu.Serves(name, ModuleCodes.Office, person));

    [LoggerMessage(Level = LogLevel.Information, Message = "Office digest queued for {Sent} person(s): {Approved} approved, {Rejected} rejected, {Open} open")]
    private static partial void LogSent(ILogger logger, int sent, int approved, int rejected, int open);
}
