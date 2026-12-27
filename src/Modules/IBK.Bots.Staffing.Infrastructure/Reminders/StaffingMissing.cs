using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Reminders;
using IBK.Bots.Staffing.Infrastructure.Flows;

namespace IBK.Bots.Staffing.Infrastructure.Reminders;

/// <summary>
/// The first reminder kind in the system (plan/10 §4, plan/14 §4): «ще не подано, хто працював». An admin writes one
/// rule for a site — 18:00, weekdays, only if missing — and every foreman assigned to it hears once, in the evening,
/// only while the day really has no report. The moment somebody sends one, the others are not written to at all,
/// because what is missing belongs to the object and not to a person.
/// <para>
/// 👷 Подати зараз opens this module's flow with the object already chosen, so the reminder costs one tap and the
/// report costs the two that follow.
/// </para>
/// </summary>
public sealed class StaffingMissing(ReportService reports) : IReminderKind
{
    public const string KindCode = "staffing_missing";

    public string Code => KindCode;

    public string ModuleCode => ModuleCodes.Staffing;

    public string TextKey => "staffing.reminder.missing";

    public Task<bool> IsMissingAsync(long userId, long? objectId, DateOnly day, CancellationToken cancellationToken) =>
        reports.IsMissingAsync(userId, objectId, day, cancellationToken);

    /// <summary>The report flow, on the object the rule is about; the day step still asks which day it was.</summary>
    public FlowStart StartAction(long? objectId) => new(ReportFlow.FlowCode, objectId);
}
