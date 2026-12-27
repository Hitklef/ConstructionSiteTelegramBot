namespace IBK.Bots.Core.Abstractions.MasterData;

/// <summary>
/// The write side of people (plan/05 §4, used by the admin module in part 18): create, edit, assign objects or all of
/// them, set the roles, deactivate and reactivate. Every call writes <c>audit_log</c> and refreshes the cache. Deletion
/// does not exist — a person is deactivated, a role is revoked with its row kept, and only SQL can remove a row
/// (SECURITY §2).
/// </summary>
public interface IUserAdministration
{
    /// <summary>Creates a person from an admin screen or the foremen import.</summary>
    Task<Result<UserInfo>> CreateAsync(NewUser user, long? actorUserId, CancellationToken cancellationToken = default);

    /// <summary>Changes name, language or Telegram username; <see langword="null"/> leaves a field as it is.</summary>
    Task<Result<UserInfo>> UpdateAsync(long userId, UserEdit edit, long? actorUserId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds one role to the ones this person holds — a role they already hold changes nothing, a revoked one is given
    /// back (a person may hold several since 2026-09-28; the foremen import grants the first one this way).
    /// </summary>
    Task<Result<UserInfo>> GrantRoleAsync(long userId, string roleCode, long? actorUserId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes the roles of this person exactly these: the missing ones granted, the others revoked (their rows stay,
    /// with the moment and the administrator). At least one role is kept (<see cref="MasterDataErrors.RolesEmpty"/>),
    /// and an administrator cannot take the admin role from themselves (<see cref="MasterDataErrors.CannotDropOwnAdmin"/>)
    /// — the panel is where they would have to give it back.
    /// </summary>
    Task<Result<UserInfo>> SetRolesAsync(long userId, IReadOnlyList<string> roleCodes, long? actorUserId, CancellationToken cancellationToken = default);

    /// <summary>
    /// «Усі об'єкти»: the person works on every object, the ones created later included, without an assignment to each
    /// (see <see cref="UserInfo.AllObjects"/>). The explicit assignments are kept as they are and count again when this
    /// is switched off.
    /// </summary>
    Task<Result<UserInfo>> SetAllObjectsAsync(long userId, bool allObjects, long? actorUserId, CancellationToken cancellationToken = default);

    /// <summary>Replaces the set of objects this person works on.</summary>
    Task<Result<UserInfo>> AssignObjectsAsync(long userId, IReadOnlyList<long> objectIds, long? actorUserId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deactivates (globally, for every bot and module) or reactivates a person. Nobody switches themselves off
    /// (<see cref="MasterDataErrors.CannotDisableSelf"/>): an administrator who did would have no panel to undo it from.
    /// </summary>
    Task<Result<UserInfo>> SetActiveAsync(long userId, bool isActive, long? actorUserId, CancellationToken cancellationToken = default);

    /// <summary>Binds a Telegram account to the person with this phone number — the last step of onboarding (part 08).</summary>
    Task<Result<UserInfo>> BindTelegramAsync(string phone, long telegramUserId, string? telegramUsername, CancellationToken cancellationToken = default);

    /// <summary>Records that the bot is blocked by this person, or clears it on the next <c>/start</c> (NOTIFICATIONS §3).</summary>
    Task<Result> SetBotBlockedAsync(long userId, bool blocked, CancellationToken cancellationToken = default);
}

/// <summary>A new person. The phone is the identity and is normalised to E.164; everything else may change later.</summary>
/// <param name="FullName">Name as the admin typed it.</param>
/// <param name="Phone">Any spelling; stored as E.164.</param>
/// <param name="RoleCode">The role to grant right away, or <see langword="null"/> to grant it later.</param>
/// <param name="ObjectIds">Objects to assign right away.</param>
/// <param name="Language">uk / en / ru; the default when omitted.</param>
/// <param name="TelegramUserId">
/// Known Telegram id — the import brings one, and so does a contact card the admin panel is sent — or
/// <see langword="null"/> until onboarding. An id already bound to somebody is refused (<see cref="MasterDataErrors.TelegramTaken"/>).
/// </param>
public sealed record NewUser(
    string FullName,
    string? Phone,
    string? RoleCode = null,
    IReadOnlyList<long>? ObjectIds = null,
    string Language = Languages.Default,
    long? TelegramUserId = null)
{
    /// <summary>Several roles at once (the admin panel's form); when set, it is used instead of <see cref="RoleCode"/>.</summary>
    public IReadOnlyList<string>? Roles { get; init; }

    /// <summary>«Усі об'єкти» from the start (<see cref="UserInfo.AllObjects"/>).</summary>
    public bool AllObjects { get; init; }

    /// <summary>The username Telegram's picker showed, when the person came from it; informational only.</summary>
    public string? TelegramUsername { get; init; }

    /// <summary>The roles this person is created with, whichever way they were given.</summary>
    public IReadOnlyList<string> RolesToGrant => Roles ?? (RoleCode is { } role ? [role] : []);
}

/// <summary>Fields an admin may change; <see langword="null"/> means "leave as it is".</summary>
public sealed record UserEdit(string? FullName = null, string? Language = null, string? TelegramUsername = null, string? Phone = null);

/// <summary>The write side of construction objects (plan/05 §4; the screens are part 18).</summary>
public interface IObjectAdministration
{
    Task<Result<ObjectInfo>> CreateAsync(NewObject constructionObject, long? actorUserId, CancellationToken cancellationToken = default);

    Task<Result<ObjectInfo>> UpdateAsync(long objectId, ObjectEdit edit, long? actorUserId, CancellationToken cancellationToken = default);

    /// <summary>Archives (disappears from pickers, stays in history) or brings an object back.</summary>
    Task<Result<ObjectInfo>> SetStatusAsync(long objectId, string status, long? actorUserId, CancellationToken cancellationToken = default);

    /// <summary>Replaces the foremen assigned to this object.</summary>
    Task<Result<ObjectInfo>> AssignForemenAsync(long objectId, IReadOnlyList<long> userIds, long? actorUserId, CancellationToken cancellationToken = default);

    /// <summary>The next request number of this object (<c>SON-00045</c>), consumed in one statement (part 16).</summary>
    Task<Result<int>> NextRequestNumberAsync(long objectId, CancellationToken cancellationToken = default);
}

/// <param name="Code">Short unique code (<c>SON</c>), upper case.</param>
/// <param name="Name">Full name shown to people.</param>
/// <param name="DriveFolderId">Google Drive folder, when it already exists (part 12).</param>
public sealed record NewObject(string Code, string Name, string? DriveFolderId = null);

/// <summary>Fields an admin may change; <see langword="null"/> means "leave as it is".</summary>
public sealed record ObjectEdit(string? Code = null, string? Name = null, string? DriveFolderId = null);

/// <summary>
/// The write side of the runtime settings (plan/05 §4): an admin changes a global value or sets an override for one
/// object or one person. Values are validated against the key's type before they reach the database, every change is
/// audited, and the caches of every process are refreshed through <c>NOTIFY</c>.
/// </summary>
public interface ISettingsAdministration
{
    /// <summary>Sets the platform-wide value of a key.</summary>
    Task<Result> SetGlobalAsync(string key, string? value, long? actorUserId, CancellationToken cancellationToken = default);

    /// <summary>Sets the value for one object or one person; only keys marked scoped accept overrides.</summary>
    Task<Result> SetOverrideAsync(string key, string scopeType, long scopeId, string? value, long? actorUserId, CancellationToken cancellationToken = default);

    /// <summary>Drops an override back to the inherited value (the row stays, deactivated — rows are never deleted).</summary>
    Task<Result> ClearOverrideAsync(string key, string scopeType, long scopeId, long? actorUserId, CancellationToken cancellationToken = default);
}

/// <summary>The failures the master-data services return (part 06 gives them their user-facing texts).</summary>
public static class MasterDataErrors
{
    public const string RolesEmpty = "users.roles_empty";
    public const string CannotDropOwnAdmin = "users.cannot_drop_own_admin";
    public const string CannotDisableSelf = "users.cannot_disable_self";
    public const string TelegramTaken = "users.telegram_taken";
    public const string UserNotFound = "users.not_found";
    public const string PhoneInvalid = "users.phone_invalid";
    public const string PhoneTaken = "users.phone_taken";
    public const string RoleUnknown = "users.role_unknown";
    public const string LanguageUnsupported = "users.language_unsupported";
    public const string ObjectNotFound = "objects.not_found";
    public const string ObjectCodeTaken = "objects.code_taken";
    public const string ObjectNameTaken = "objects.name_taken";
    public const string ObjectCodeInvalid = "objects.code_invalid";
    public const string ObjectStatusUnknown = "objects.status_unknown";
    public const string SettingUnknown = "settings.unknown_key";
    public const string SettingValueInvalid = "settings.value_invalid";
    public const string SettingNotScoped = "settings.not_scoped";
    public const string SettingScopeUnknown = "settings.scope_unknown";
}
