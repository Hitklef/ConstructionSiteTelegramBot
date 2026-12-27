using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Reminders;

namespace IBK.Bots.Admin.Infrastructure;

/// <summary>
/// Everything the panel writes, in one place. It is deliberately thin: each method is a call to a Core
/// administration service plus one log line, because the rules — a phone that is already taken, a code or a name that
/// is already used, an administrator taking their own admin role — belong to those services and must give the same
/// answer from the panel as from a seeder or a test. A rule re-implemented here would be a rule with two versions.
/// </summary>
public sealed class AdminService(
    IUserAdministration people,
    IObjectAdministration sites,
    ISettingsAdministration settings,
    IInvites invites,
    IReminderRules rules,
    IIncidentService incidents,
    IJobs jobs,
    ITexts texts)
{
    /// <summary>The error's own sentence in this person's language, falling back to the code when nobody wrote one.</summary>
    public string Explain(AppError? error, string language)
    {
        string key = "admin.error." + (error?.Code ?? "unknown");
        string text = texts.Resolve(key, language);
        return text == key ? texts.Resolve("admin.error.unknown", language) : text;
    }

    public async Task<Result<ObjectInfo>> CreateObjectAsync(string code, string name, long actor, CancellationToken cancellationToken)
    {
        Result<ObjectInfo> created = await sites.CreateAsync(new NewObject(code, name), actor, cancellationToken);
        if (created.IsSuccess)
        {
            await NoteAsync(AdminEvents.ObjectCreated, $"object {created.Value!.Code} created", actor, created.Value.Id, cancellationToken);
        }

        return created;
    }

    /// <summary>The form's changes to an object's name and code, whichever of the two changed (null leaves one as it is).</summary>
    public Task<Result<ObjectInfo>> EditObjectAsync(long objectId, string? name, string? code, long actor, CancellationToken cancellationToken) =>
        sites.UpdateAsync(objectId, new ObjectEdit(Code: code, Name: name), actor, cancellationToken);

    public Task<Result<ObjectInfo>> SetObjectStatusAsync(long objectId, string status, long actor, CancellationToken cancellationToken) =>
        sites.SetStatusAsync(objectId, status, actor, cancellationToken);

    public Task<Result<ObjectInfo>> AssignForemenAsync(long objectId, IReadOnlyList<long> userIds, long actor, CancellationToken cancellationToken) =>
        sites.AssignForemenAsync(objectId, userIds, actor, cancellationToken);

    /// <summary>The new person's form, saved: every role at once, the objects or «усі», and the account a contact brought.</summary>
    public async Task<Result<UserInfo>> CreatePersonAsync(NewUser person, long actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(person);

        Result<UserInfo> created = await people.CreateAsync(person, actor, cancellationToken);
        if (created.IsSuccess)
        {
            await NoteAsync(
                AdminEvents.PersonCreated,
                $"person {created.Value!.Id.ToString(CultureInfo.InvariantCulture)} created as {string.Join(",", created.Value.Roles)}"
                + (created.Value.TelegramUserId is null ? string.Empty : ", bound from a contact"),
                actor,
                null,
                cancellationToken);
        }

        return created;
    }

    public Task<Result<UserInfo>> RenamePersonAsync(long userId, string fullName, long actor, CancellationToken cancellationToken) =>
        people.UpdateAsync(userId, new UserEdit(FullName: fullName), actor, cancellationToken);

    /// <summary>
    /// Somebody's number — typed wrong, or a new SIM. A person who has joined stays bound: the account is kept by its
    /// Telegram id, and the number is only how they would be recognised from another account.
    /// </summary>
    public Task<Result<UserInfo>> ChangePhoneAsync(long userId, string phone, long actor, CancellationToken cancellationToken) =>
        people.UpdateAsync(userId, new UserEdit(Phone: phone), actor, cancellationToken);

    /// <summary>The language the bot speaks to somebody in: Help's switch, set from the panel for them or for oneself.</summary>
    public Task<Result<UserInfo>> SetLanguageAsync(long userId, string language, long actor, CancellationToken cancellationToken) =>
        people.UpdateAsync(userId, new UserEdit(Language: language), actor, cancellationToken);

    public Task<Result<UserInfo>> SetPersonActiveAsync(long userId, bool active, long actor, CancellationToken cancellationToken) =>
        people.SetActiveAsync(userId, active, actor, cancellationToken);

    /// <summary>The roles become exactly these (several per person since 2026-09-28); the service guards the admin's own.</summary>
    public async Task<Result<UserInfo>> SetRolesAsync(long userId, IReadOnlyList<string> roles, long actor, CancellationToken cancellationToken)
    {
        Result<UserInfo> saved = await people.SetRolesAsync(userId, roles, actor, cancellationToken);
        if (saved.IsSuccess)
        {
            await NoteAsync(
                AdminEvents.RolesChanged,
                $"roles of user {userId.ToString(CultureInfo.InvariantCulture)}: {string.Join(",", saved.Value!.Roles)}",
                actor,
                null,
                cancellationToken);
        }

        return saved;
    }

    /// <summary>The objects somebody works on, and whether that is every one of them («усі», the new ones included).</summary>
    public async Task<Result<UserInfo>> SetObjectsAsync(
        long userId,
        IReadOnlyList<long> objectIds,
        bool allObjects,
        long actor,
        CancellationToken cancellationToken)
    {
        Result<UserInfo> assigned = await people.AssignObjectsAsync(userId, objectIds, actor, cancellationToken);
        return assigned.IsSuccess
            ? await people.SetAllObjectsAsync(userId, allObjects, actor, cancellationToken)
            : assigned;
    }

    public async Task<Result<Invite>> InviteAsync(long userId, long actor, CancellationToken cancellationToken)
    {
        Result<Invite> issued = await invites.IssueAsync(userId, actor, cancellationToken);
        if (issued.IsSuccess)
        {
            await NoteAsync(AdminEvents.InviteIssued, $"invitation issued for user {userId}", actor, null, cancellationToken);
        }

        return issued;
    }

    public Task<Invite?> OutstandingInviteAsync(long userId, CancellationToken cancellationToken) =>
        invites.OutstandingAsync(userId, cancellationToken);

    /// <summary>
    /// 🔗 on an administrator's card (plan/18 §4): the monitoring-group link sent again through the job that sends the
    /// first one — for a link that expired, or an administrator created in SQL. Drawn on no screen until 2026-10-02.
    /// </summary>
    public Task ResendMonitoringLinkAsync(long userId, CancellationToken cancellationToken) =>
        jobs.EnqueueAsync(Core.MasterData.UserAdministration.MonitoringInviteFor(userId), cancellationToken);

    /// <summary>
    /// Switches a module on or off for one object or one person. "Default" is not a third value — it is the absence
    /// of an override, which is why clearing is its own call and not a write of the global value (plan/18 §4).
    /// </summary>
    public async Task<Result> SetAccessAsync(
        string moduleCode,
        string? scopeType,
        long scopeId,
        bool? allowed,
        long actor,
        CancellationToken cancellationToken)
    {
        string key = "access.module." + moduleCode;
        Result written = scopeType is null
            ? await settings.SetGlobalAsync(key, Value(allowed), actor, cancellationToken)
            : allowed is null
                ? await settings.ClearOverrideAsync(key, scopeType, scopeId, actor, cancellationToken)
                : await settings.SetOverrideAsync(key, scopeType, scopeId, Value(allowed), actor, cancellationToken);

        if (written.IsSuccess)
        {
            await NoteAsync(
                AdminEvents.AccessChanged,
                $"{key} {scopeType ?? "global"} {scopeId.ToString(CultureInfo.InvariantCulture)} = {allowed?.ToString() ?? "default"}",
                actor,
                null,
                cancellationToken);
        }

        return written;

        static string? Value(bool? allowed) => allowed is null ? null : allowed.Value ? "true" : "false";
    }

    public async Task<Result> SetSettingAsync(string key, string value, long actor, CancellationToken cancellationToken)
    {
        Result written = await settings.SetGlobalAsync(key, value, actor, cancellationToken);
        if (written.IsSuccess)
        {
            await NoteAsync(AdminEvents.SettingChanged, $"{key} = {value}", actor, null, cancellationToken);
        }

        return written;
    }

    public async Task<Result<ReminderRule>> CreateRuleAsync(NewReminderRule rule, long actor, CancellationToken cancellationToken)
    {
        Result<ReminderRule> created = await rules.CreateAsync(rule, actor, cancellationToken);
        if (created.IsSuccess)
        {
            await NoteAsync(AdminEvents.RuleCreated, $"reminder rule {created.Value!.Id.ToString(CultureInfo.InvariantCulture)} ({created.Value.Kind}) created", actor, null, cancellationToken);
        }

        return created;
    }

    public Task<Result<ReminderRule>> SetRuleStatusAsync(long ruleId, string status, long actor, CancellationToken cancellationToken) =>
        rules.SetStatusAsync(ruleId, status, actor, cancellationToken);

    public Task<IReadOnlyList<ReminderRule>> RulesAsync(CancellationToken cancellationToken) =>
        rules.ListAsync(cancellationToken: cancellationToken);

    /// <summary>
    /// One line in the log saying what an administrator changed. The audit table already holds the same fact as a
    /// record; this is the copy an administrator can find by its incident code and read in the chain — which is what
    /// «хто це зробив» is actually asked with.
    /// </summary>
    private async Task NoteAsync(string code, string what, long actor, long? objectId, CancellationToken cancellationToken) =>
        _ = await incidents.RecordAsync(
            new AppError(code, ErrorLevel.Info, what),
            new IncidentContext(ModuleCodes.Admin, UserId: actor, ObjectId: objectId),
            cancellationToken);

    /// <summary>A number as the settings screen writes it back; the value type decides what is acceptable.</summary>
    public static string Number(decimal value) =>
        value == decimal.Truncate(value)
            ? decimal.Truncate(value).ToString(CultureInfo.InvariantCulture)
            : value.ToString("0.###", CultureInfo.InvariantCulture);
}
