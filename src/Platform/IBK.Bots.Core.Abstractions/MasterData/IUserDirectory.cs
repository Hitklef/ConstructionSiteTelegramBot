namespace IBK.Bots.Core.Abstractions.MasterData;

/// <summary>
/// Who the platform knows, served from memory (ARCHITECTURE §2 caches, R10): every update resolves its person here
/// without touching the database. The snapshot is refreshed by <c>NOTIFY master_changed</c>, so a change made anywhere
/// is visible in every process within ~200 ms.
/// </summary>
public interface IUserDirectory
{
    /// <summary>The person behind a Telegram account, or <see langword="null"/> when nobody claimed it yet (onboarding).</summary>
    UserInfo? FindByTelegramUserId(long telegramUserId);

    /// <summary>The person with this phone number (any spelling; normalised to E.164 first).</summary>
    UserInfo? FindByPhone(string phone);

    UserInfo? FindById(long userId);

    /// <summary>Everyone, in name order; admin screens and reports only — never the hot path.</summary>
    IReadOnlyList<UserInfo> All();

    /// <summary>Active people holding the given role; used to address the office or the admins.</summary>
    IReadOnlyList<UserInfo> WithRole(string roleCode);

    /// <summary>
    /// Active people assigned to the object by name (reminders, notifications). A person with «усі об'єкти» may use
    /// every object and is assigned to none of them (<see cref="UserInfo.AllObjects"/>).
    /// </summary>
    IReadOnlyList<UserInfo> AssignedTo(long objectId);
}
