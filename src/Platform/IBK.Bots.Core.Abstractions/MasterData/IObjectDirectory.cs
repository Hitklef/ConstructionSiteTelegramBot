namespace IBK.Bots.Core.Abstractions.MasterData;

/// <summary>The construction objects, served from the same snapshot as <see cref="IUserDirectory"/>.</summary>
public interface IObjectDirectory
{
    ObjectInfo? FindById(long objectId);

    /// <summary>By the short code an admin gave it (case-insensitive), e.g. <c>SON</c>.</summary>
    ObjectInfo? FindByCode(string code);

    /// <summary>
    /// By name, as the old spreadsheets identify a project (import, legacy paths) — compared as people compare names:
    /// case and repeated spaces aside, which is also what makes a name taken in the admin panel.
    /// </summary>
    ObjectInfo? FindByName(string name);

    /// <summary>Active objects in name order (pickers).</summary>
    IReadOnlyList<ObjectInfo> Active();

    /// <summary>Everything, archived included (admin screens, reports).</summary>
    IReadOnlyList<ObjectInfo> All();

    /// <summary>
    /// The active objects this person may work on, in name order — what a picker shows a foreman: the assigned ones, or
    /// every active one for somebody with «усі об'єкти» (<see cref="UserInfo.AllObjects"/>).
    /// </summary>
    IReadOnlyList<ObjectInfo> ForUser(long userId);
}
