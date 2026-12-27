using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Core.Localization;
using IBK.Bots.Staffing.Application.Abstractions;
using IBK.Bots.Staffing.Domain;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Staffing.Infrastructure.Flows;

/// <summary>
/// What this module actually does (plan/14 §4): write a report, replace the day's earlier one and keep it, take one
/// back inside the window, and answer "what did I send today". The flow and the callback handler are thin — they
/// resolve the person and call in here, and every check that matters happens on this side of the door.
/// </summary>
public sealed partial class ReportService(
    IReportStore reports,
    IUserDirectory users,
    IObjectDirectory objects,
    BotRegistry bots,
    ISettings settings,
    IClock clock,
    IAudit audit,
    IIncidentService incidents,
    ITexts texts,
    ReportCards cards,
    ILogger<ReportService> logger)
{
    /// <summary>plan/05 §4: how long after sending a foreman may still take his report back.</summary>
    public const string CancelWindowSetting = "staffing.cancel_window_minutes";

    /// <summary>plan/05 §4: how far back a report may be dated; the date step enforces it.</summary>
    public const string BackdateSetting = "staffing.max_backdate_days";

    /// <summary>The cards, for the steps that draw lists of their own.</summary>
    public ReportCards Cards => cards;

    /// <summary>✅ on the card, or the card skipped by the policy gate: the report is written and the day is closed.</summary>
    public async Task<FlowResult> SubmitAsync(FlowContext context, IReadOnlyList<PersonName> people, int messageId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(people);

        long objectId = context.Draft.ObjectId ?? throw new InvalidOperationException("The report flow reached the write without an object.");
        DateOnly workDate = Day(context);

        ReportWrite write = await reports.SubmitAsync(
            new NewReport(objectId, context.User.Id, workDate, people, bots.Require(context.Bot), context.ChatId, messageId),
            clock.UtcNow,
            cancellationToken);

        await audit.RecordAsync(
            Audit(write.IsReplacement ? "staffing.report_replaced" : "staffing.report_submitted", write.Report, context.User.Id),
            cancellationToken);
        await incidents.RecordAsync(
            new AppError(
                write.IsReplacement ? StaffingEvents.Replaced : StaffingEvents.Submitted,
                ErrorLevel.Info,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"report #{write.Report.Id}: {write.Report.PeopleCount} person(s) on object {objectId} for {workDate:yyyy-MM-dd}")),
            Context(write.Report, context.User.Id),
            cancellationToken);

        LogWritten(logger, write.Report.Id, objectId, write.Report.PeopleCount, write.IsReplacement);
        return cards.Written(
            write.Report,
            write.Replaced,
            write.Replaced is null ? string.Empty : users.FindById(write.Replaced.UserId)?.FullName ?? string.Empty,
            CancelWindow(context.User.Id, objectId),
            context.Language);
    }

    /// <summary>↩️: the report is cancelled while the window is open, and the object's day is free again.</summary>
    public async Task<(string Toast, FlowResult? Card)> CancelAsync(long reportId, UserInfo actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);

        StaffingReport? report = await OwnAsync(reportId, actor, cancellationToken);
        if (report is null)
        {
            return (texts.Resolve("callback.expired", actor.Language), null);
        }

        if (!report.IsCurrent)
        {
            // Replaced by a later report, or cancelled already (from «📋 Мої записи», whose cancel does not edit the
            // old result card): two different answers — until 2026-10-02 both read «замінено».
            return (texts.Resolve(report.Status == ReportStatuses.Cancelled ? "staffing.toast.cancelled_already" : "staffing.toast.replaced", actor.Language), null);
        }

        int window = CancelWindow(actor.Id, report.ObjectId);
        if (clock.UtcNow - report.SubmittedAt > TimeSpan.FromMinutes(window))
        {
            return (texts.Resolve("staffing.toast.window", actor.Language, window), null);
        }

        if (!await reports.CancelAsync(report.Id, actor.Id, clock.UtcNow, cancellationToken))
        {
            return (texts.Resolve("callback.expired", actor.Language), null);
        }

        await audit.RecordAsync(Audit("staffing.report_cancelled", report, actor.Id), cancellationToken);
        await incidents.RecordAsync(
            new AppError(StaffingEvents.Cancelled, ErrorLevel.Info, $"report #{report.Id} cancelled by the foreman"),
            Context(report, actor.Id),
            cancellationToken);

        return (texts.Resolve("staffing.toast.cancelled", actor.Language), cards.Cancelled(report, actor.Language));
    }

    /// <summary>Whether ↩️ still applies to this report for this person, right now.</summary>
    public bool CanUndo(StaffingReport report, UserInfo actor)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(actor);

        return report.IsCurrent
            && report.UserId == actor.Id
            && clock.UtcNow - report.SubmittedAt <= TimeSpan.FromMinutes(CancelWindow(actor.Id, report.ObjectId));
    }

    public int CancelWindow(long userId, long? objectId)
    {
        int minutes = settings.Resolve<int>(CancelWindowSetting, userId, objectId);
        return minutes > 0 ? minutes : 60;
    }

    /// <summary>The report the day already has for this object, if any — what the card warns about.</summary>
    public Task<StaffingReport?> CurrentAsync(long objectId, DateOnly workDate, CancellationToken cancellationToken) =>
        reports.CurrentAsync(objectId, workDate, cancellationToken);

    /// <summary>The names this person last wrote for this object — what «👥 Як минулого разу» offers.</summary>
    public Task<StaffingReport?> PreviousAsync(long objectId, long userId, DateOnly before, CancellationToken cancellationToken) =>
        reports.PreviousAsync(objectId, userId, before, cancellationToken);

    /// <summary>What this person sent for a work day, newest first.</summary>
    public Task<IReadOnlyList<StaffingReport>> OfDayAsync(long userId, DateOnly workDate, CancellationToken cancellationToken) =>
        reports.OfDayAsync(userId, workDate, cancellationToken);

    /// <summary>Whether the object's day is still without a report — the reminder's question (plan/14 §4).</summary>
    public async Task<bool> IsMissingAsync(long userId, long? objectId, DateOnly day, CancellationToken cancellationToken) =>
        objectId is { } site
            ? await reports.CurrentAsync(site, day, cancellationToken) is null
            : !await reports.HasAnyAsync(userId, day, cancellationToken);

    /// <summary>The object's name, for a line that names it.</summary>
    public string ObjectName(long objectId) => objects.FindById(objectId)?.Name ?? string.Empty;

    /// <summary>Who sent a report, for the line that warns it is about to be replaced.</summary>
    public string AuthorName(long userId) => users.FindById(userId)?.FullName ?? string.Empty;

    /// <summary>The work day the flow settled on.</summary>
    public static DateOnly Day(FlowContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return DateOnly.TryParseExact(context.Draft.Get<string>(ReportFlow.DayKey), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day)
            ? day
            : Formats.Today(context.Clock);
    }

    /// <summary>
    /// The report, when it is this person's. A press on somebody else's — a forwarded keyboard, a forged payload — is
    /// a toast for them and a line for the monitoring group (SECURITY §3, part 24).
    /// </summary>
    private async Task<StaffingReport?> OwnAsync(long reportId, UserInfo actor, CancellationToken cancellationToken)
    {
        StaffingReport? report = await reports.FindAsync(reportId, cancellationToken);
        if (report is null)
        {
            return null;
        }

        if (report.UserId != actor.Id)
        {
            await incidents.RecordAsync(
                new AppError(CoreEvents.CallbackRefused, ErrorLevel.Notice, $"report #{report.Id} of user {report.UserId} pressed by user {actor.Id}"),
                Context(report, actor.Id),
                cancellationToken);
            return null;
        }

        return report;
    }

    private static IncidentContext Context(StaffingReport report, long? actorUserId) =>
        new(
            ModuleCodes.Staffing,
            "uk",
            CorrelationScope.Id ?? Guid.Empty,
            null,
            null,
            actorUserId ?? report.UserId,
            report.ObjectId,
            "report",
            report.Id);

    private static AuditRecord Audit(string action, StaffingReport report, long actorUserId) =>
        new(
            action,
            "staffing.reports",
            report.Id.ToString(CultureInfo.InvariantCulture),
            actorUserId,
            null,
            ModuleCodes.Staffing,
            report.ObjectId,
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["work_date"] = report.WorkDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["people"] = report.PeopleCount.ToString(CultureInfo.InvariantCulture),
            },
            CorrelationScope.Id ?? Guid.Empty);

    [LoggerMessage(Level = LogLevel.Information, Message = "Staffing report {ReportId}: object {ObjectId}, {People} person(s), replacement {IsReplacement}")]
    private static partial void LogWritten(ILogger logger, long reportId, long objectId, int people, bool isReplacement);
}
