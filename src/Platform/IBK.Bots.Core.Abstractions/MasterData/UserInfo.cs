namespace IBK.Bots.Core.Abstractions.MasterData;

/// <summary>
/// One person as the hot path sees them (DB_SCHEMA §1.2 <c>core.users</c>): an immutable snapshot served from the
/// master-data cache, never a tracked entity. Roles and objects come with it, because every handler needs them to
/// decide what this person may do (SECURITY §3).
/// </summary>
/// <param name="Id">Primary key of <c>core.users</c>.</param>
/// <param name="FullName">Name as an admin entered it.</param>
/// <param name="Phone">E.164, unique when present; the identity a Telegram account is bound to by sharing a contact. Absent for a person added from Telegram's picker, who is bound by the account from the start (2026-10-06).</param>
/// <param name="TelegramUserId">Telegram id, once the person shared their contact; <see langword="null"/> before that.</param>
/// <param name="TelegramUsername">@name at the last update, for admin screens only.</param>
/// <param name="Language">uk / en / ru.</param>
/// <param name="IsActive">False = the person keeps their history but may only see "contact the administrator".</param>
/// <param name="BotBlockedAt">When the bot noticed it was blocked by this person; cleared on the next <c>/start</c>.</param>
/// <param name="Roles">Role codes held now (revoked ones are history), in the order of <see cref="RoleCodes.All"/>.</param>
/// <param name="ObjectIds">Objects this person is assigned to (<c>core.user_objects</c>) — explicitly, one by one.</param>
/// <param name="AllObjects">
/// Works on every object, the ones created later included, without being assigned to each (<c>users.all_objects</c>,
/// owner's decision 2026-09-28): an administrator acting as a foreman or an estimator, an estimator of the whole firm.
/// Such a person may use every object but is <i>assigned</i> to none of them — per-object reminders and the foremen
/// listed on an object's card are for the people assigned to it.
/// </param>
public sealed record UserInfo(
    long Id,
    string FullName,
    string? Phone,
    long? TelegramUserId,
    string? TelegramUsername,
    string Language,
    bool IsActive,
    DateTimeOffset? BotBlockedAt,
    IReadOnlyList<string> Roles,
    IReadOnlyList<long> ObjectIds,
    bool AllObjects = false)
{
    public bool HasRole(string roleCode) => Roles.Contains(roleCode, StringComparer.Ordinal);

    public bool IsAdmin => HasRole(RoleCodes.Admin);

    public bool IsForeman => HasRole(RoleCodes.Foreman);

    /// <summary>Whether this person may act on the given object (SECURITY §3: checked at execution time, not at render time).</summary>
    public bool CanUseObject(long objectId) => AllObjects || ObjectIds.Contains(objectId);

    /// <summary>Whether this person is assigned to the object by name — «усі об'єкти» is not an assignment to each.</summary>
    public bool IsAssignedTo(long objectId) => ObjectIds.Contains(objectId);

    /// <summary>The person is known and allowed to work; everything else gets the onboarding or the "contact administrator" screen.</summary>
    public bool CanWork => IsActive && TelegramUserId is not null && Roles.Count > 0;
}
