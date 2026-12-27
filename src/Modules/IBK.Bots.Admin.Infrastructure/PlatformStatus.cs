using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Notifications;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Data.Ai;
using IBK.Bots.Core.Data.Dispatch;
using IBK.Bots.Core.Data.Entities;
using IBK.Bots.Core.Data.Jobs;
using IBK.Bots.Core.Data.Logging;

namespace IBK.Bots.Admin.Infrastructure;

/// <summary>
/// What 📡 Стан reads (plan/18 §4). It asks the things that already know rather than computing anything: the job
/// table its own counts, the outbox its own, the approvals their tally, the log its error count, the AI runs their
/// month. Nothing here is cached and nothing is aggregated anywhere else — a status screen that showed a number the
/// rest of the system does not agree with would be worse than no status screen.
/// <para>
/// One honest limit, and it is the same one part 24 wrote down: <see cref="IServiceState"/> is this process's view.
/// A deployment behind more than one container shows whichever container answered, which is why the screen says
/// "цей процес" rather than "система".
/// </para>
/// </summary>
public sealed class PlatformStatus(
    JobStore jobs,
    NotificationStore outbox,
    AppLogStore logs,
    AiRunStore ai,
    IApprovals approvals,
    IServiceState state,
    IReadinessGate readiness,
    DraftStore drafts,
    IUserDirectory users,
    IClock clock)
{
    public async Task<StatusSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = clock.UtcNow;
        DateTimeOffset dayStart = now.AddHours(-24);
        DateTimeOffset monthStart = new(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);

        int scheduled = await jobs.CountAsync(JobStatuses.Scheduled, cancellationToken).ConfigureAwait(false);
        int failed = await jobs.CountAsync(JobStatuses.Error, cancellationToken).ConfigureAwait(false);
        int pending = await outbox.CountAsync(NotificationStatuses.Pending, cancellationToken).ConfigureAwait(false);
        DateTimeOffset? nextJob = await jobs.NextDueAsync(cancellationToken).ConfigureAwait(false);
        int errors = await logs
            .CountAsync(dayStart, AppLogRow.StoredLevelOf(ErrorLevel.Error), cancellationToken)
            .ConfigureAwait(false);
        decimal spend = await ai.SpendSinceAsync(monthStart, null, cancellationToken).ConfigureAwait(false);
        ApprovalTally office = await approvals
            .TallyForRoleAsync(RoleCodes.Office, DateOnly.FromDateTime(now.UtcDateTime), cancellationToken)
            .ConfigureAwait(false);

        return new StatusSnapshot(
            readiness.IsReady,
            readiness.NotReadyReason,
            [.. state.Degraded],
            scheduled,
            failed,
            nextJob,
            pending,
            errors,
            spend,
            office.Open,
            [.. OpenDrafts()]);
    }

    /// <summary>
    /// The conversations open right now, newest first — 🧹 Активні чернетки. A draft with no person behind it is
    /// somebody still on the onboarding screen; it is counted and not named, because there is no name to give.
    /// </summary>
    private IEnumerable<OpenDraft> OpenDrafts() =>
        drafts.Snapshot()
            .OrderByDescending(static draft => draft.StartedAt)
            .Take(OpenDraftsShown)
            .Select(draft => new OpenDraft(
                draft.UserId,
                draft.UserId is { } id
                    ? users.All().FirstOrDefault(person => person.Id == id)?.FullName ?? string.Empty
                    : string.Empty,
                draft.ModuleCode,
                draft.FlowCode,
                draft.StepCode,
                draft.StartedAt));

    /// <summary>How many stuck conversations the screen lists before it stops being a screen.</summary>
    public const int OpenDraftsShown = 10;
}

/// <summary>One reading of the platform, as one screen shows it.</summary>
/// <param name="IsReady">Whether this process is serving.</param>
/// <param name="NotReadyReason">Why not, when it is not.</param>
/// <param name="Degraded">The dependencies this process thinks are unwell.</param>
/// <param name="ScheduledJobs">Work waiting in the queue.</param>
/// <param name="FailedJobs">Work that gave up; the screen offers to try it again.</param>
/// <param name="NextJobAt">When the next piece of work is due.</param>
/// <param name="PendingMessages">Messages the outbox has not sent yet.</param>
/// <param name="ErrorsToday">Errors written to the log in the last twenty-four hours.</param>
/// <param name="AiSpendThisMonth">What the AI has cost since the first of the month, in dollars.</param>
/// <param name="OpenApprovals">Decisions the office has not taken.</param>
/// <param name="Drafts">Conversations open right now.</param>
public sealed record StatusSnapshot(
    bool IsReady,
    string? NotReadyReason,
    IReadOnlyList<DegradedDependency> Degraded,
    int ScheduledJobs,
    int FailedJobs,
    DateTimeOffset? NextJobAt,
    int PendingMessages,
    int ErrorsToday,
    decimal AiSpendThisMonth,
    int OpenApprovals,
    IReadOnlyList<OpenDraft> Drafts);

/// <summary>One conversation somebody is in the middle of.</summary>
/// <param name="UserId">Who, when they are known; null while they are still onboarding.</param>
/// <param name="FullName">Their name, or empty.</param>
/// <param name="ModuleCode">Which module's conversation.</param>
/// <param name="FlowCode">Which flow.</param>
/// <param name="StepCode">Where in it they are.</param>
/// <param name="StartedAt">When it began — the number that says "stuck".</param>
public sealed record OpenDraft(
    long? UserId,
    string FullName,
    string ModuleCode,
    string FlowCode,
    string StepCode,
    DateTimeOffset StartedAt);
