using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Reminders;
using IBK.Bots.Core.Data.Reminders;

namespace IBK.Bots.Core.Reminders;

/// <summary>
/// The rules, as an admin changes them (plan/10 §4). Everything an admin screen of part 18 will do to a reminder
/// goes through here, and three things are true of all of it: a rule is refused rather than written when its kind,
/// its scope or its days would make it meaningless; "delete" is a status and never a <c>DELETE</c> (SECURITY §2);
/// and every change is audited, because "who told the bot to nag me at seven?" deserves an answer.
/// <para>
/// There are no rules at all in a fresh database, by design: a platform that started reminding people because
/// somebody deployed it would be a platform people mute.
/// </para>
/// </summary>
public sealed class ReminderRules(
    ReminderStore store,
    ReminderKindRegistry kinds,
    IUserDirectory users,
    IObjectDirectory objects,
    IAudit audit,
    IClock clock) : IReminderRules
{
    /// <summary>The audited actions; permission-shaped, like every other audit code (DB_SCHEMA §1.7).</summary>
    public const string CreateAction = "reminders.create";

    public const string StatusAction = "reminders.status";

    public async Task<Result<ReminderRule>> CreateAsync(NewReminderRule rule, long? actorUserId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rule);

        if (!kinds.IsKnown(rule.Kind))
        {
            return Fail(ReminderErrors.KindUnknown, $"No module in this build handles the reminder kind \"{rule.Kind}\".");
        }

        if (!ReminderScopes.IsKnown(rule.ScopeType))
        {
            return Fail(ReminderErrors.ScopeUnknown, $"\"{rule.ScopeType}\" is neither an object nor a user.");
        }

        if (!ScopeExists(rule.ScopeType, rule.ScopeId))
        {
            return Fail(ReminderErrors.ScopeNotFound, $"The {rule.ScopeType} {rule.ScopeId.ToString(CultureInfo.InvariantCulture)} does not exist.");
        }

        if ((rule.DaysOfWeek ?? []).Any(static day => day is < 1 or > 7))
        {
            return Fail(ReminderErrors.DaysInvalid, "Days of week are 1 (Monday) to 7 (Sunday).");
        }

        ReminderRule created = await store.CreateAsync(rule, actorUserId, clock.UtcNow, cancellationToken);
        await audit.RecordAsync(
            new AuditRecord(
                CreateAction,
                "reminder_rules",
                created.Id.ToString(CultureInfo.InvariantCulture),
                actorUserId,
                ModuleCode: created.ModuleCode,
                ObjectId: created.ScopeType == ReminderScopes.ObjectScope ? created.ScopeId : null,
                Details: new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["kind"] = created.Kind,
                    ["scope"] = $"{created.ScopeType}:{created.ScopeId.ToString(CultureInfo.InvariantCulture)}",
                    ["time_local"] = created.TimeLocal.ToString("HH:mm", CultureInfo.InvariantCulture),
                    ["only_if_missing"] = created.OnlyIfMissing ? "true" : "false",
                }),
            cancellationToken);

        return created;
    }

    public async Task<Result<ReminderRule>> SetStatusAsync(long ruleId, string status, long? actorUserId, CancellationToken cancellationToken = default)
    {
        if (!ReminderStatuses.IsKnown(status))
        {
            return Fail(ReminderErrors.StatusUnknown, $"\"{status}\" is not one of active, paused or deleted.");
        }

        if (await store.SetStatusAsync(ruleId, status, clock.UtcNow, cancellationToken) is not { } changed)
        {
            return Fail(ReminderErrors.RuleNotFound, $"There is no reminder rule {ruleId.ToString(CultureInfo.InvariantCulture)}.");
        }

        await audit.RecordAsync(
            new AuditRecord(
                StatusAction,
                "reminder_rules",
                ruleId.ToString(CultureInfo.InvariantCulture),
                actorUserId,
                ModuleCode: changed.ModuleCode,
                Details: new Dictionary<string, string?>(StringComparer.Ordinal) { ["status"] = status }),
            cancellationToken);

        return changed;
    }

    public Task<IReadOnlyList<ReminderRule>> ListAsync(string? moduleCode = null, CancellationToken cancellationToken = default) =>
        store.ListAsync(moduleCode, cancellationToken);

    public Task<ReminderStatistics> StatisticsAsync(long ruleId, CancellationToken cancellationToken = default) =>
        store.StatisticsAsync(ruleId, cancellationToken);

    private bool ScopeExists(string scopeType, long scopeId) =>
        scopeType == ReminderScopes.ObjectScope
            ? objects.FindById(scopeId) is not null
            : users.FindById(scopeId) is not null;

    private static Result<ReminderRule> Fail(string code, string detail) =>
        Result.Fail<ReminderRule>(new AppError(code, ErrorLevel.Error, detail));
}
