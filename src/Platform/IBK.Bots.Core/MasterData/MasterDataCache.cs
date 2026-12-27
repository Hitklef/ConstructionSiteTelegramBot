using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Core.MasterData;

/// <summary>
/// The in-process copy of people and objects (ARCHITECTURE §2): loaded once at start, replaced whole whenever
/// PostgreSQL says something changed, and read by every handler without a query. Serves <see cref="IUserDirectory"/>
/// and <see cref="IObjectDirectory"/>; the snapshot swap is a single reference assignment, so readers never see a
/// half-updated world.
/// </summary>
public sealed class MasterDataCache(IServiceScopeFactory scopes) : IUserDirectory, IObjectDirectory, IDisposable
{
    private volatile MasterDataSnapshot _snapshot = MasterDataSnapshot.Empty;

    private readonly SemaphoreSlim _reloads = new(1, 1);

    /// <summary>The current snapshot; components that need several lookups take it once.</summary>
    public MasterDataSnapshot Snapshot => _snapshot;

    /// <summary>True once the first load finished — the readiness gate waits for it.</summary>
    public bool IsLoaded { get; private set; }

    /// <summary>
    /// Reads the four tables and swaps the snapshot. Called by the refresher on a notification and by the administration
    /// services after their own writes — and one reload at a time: two at once each read the tables and swap, and the
    /// one that read first can swap last, leaving the directory without the row a write had just returned (CI,
    /// 2026-10-15: a foreman made by the test and missing from the people page). The gate makes the reload that starts
    /// after a commit the one that reads after it.
    /// </summary>
    public async Task ReloadAsync(CancellationToken cancellationToken)
    {
        await _reloads.WaitAsync(cancellationToken);
        try
        {
            using IServiceScope scope = scopes.CreateScope();
            CoreDbContext context = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

            // Two collections per person (roles, objects): split, or EF joins both and warns about it on every start —
            // and a warning at start is a yellow line in the monitoring group on every deployment (part 21's review).
            List<UserRow> users = await context.Users.AsNoTracking()
                .AsSplitQuery()
                .Select(user => new UserRow(
                    user.Id,
                    user.FullName,
                    user.Phone,
                    user.TgUserId,
                    user.TgUsername,
                    user.Lang,
                    user.IsActive,
                    user.BotBlockedAt,
                    // A revoked role is history, not a role (its row stays: the table forbids deleting).
                    user.Roles.Where(role => role.RevokedAt == null).Select(role => role.RoleCode).ToList(),
                    user.Objects.Select(link => link.ObjectId).ToList(),
                    user.AllObjects))
                .ToListAsync(cancellationToken);

            List<ObjectRow> objects = await context.Objects.AsNoTracking()
                .Select(item => new ObjectRow(
                    item.Id,
                    item.Code,
                    item.Name,
                    item.Status,
                    item.DriveFolderId,
                    item.Foremen.Select(link => link.UserId).ToList()))
                .ToListAsync(cancellationToken);

            _snapshot = new MasterDataSnapshot(
                [.. users.Select(static row => new UserInfo(
                    row.Id, row.FullName, row.Phone, row.TgUserId, row.TgUsername, row.Lang, row.IsActive, row.BotBlockedAt,
                    [.. RoleCodes.All.Where(code => row.Roles.Contains(code, StringComparer.Ordinal))],
                    [.. row.ObjectIds.Order()],
                    row.AllObjects))],
                [.. objects.Select(static row => new ObjectInfo(row.Id, row.Code, row.Name, row.Status, row.DriveFolderId, [.. row.ForemanIds.Order()]))]);
            IsLoaded = true;
        }
        finally
        {
            _reloads.Release();
        }
    }

    public UserInfo? FindByTelegramUserId(long telegramUserId) => _snapshot.UserByTelegramId(telegramUserId);

    public UserInfo? FindByPhone(string phone) => _snapshot.UserByPhone(phone);

    public UserInfo? FindById(long userId) => _snapshot.UserById(userId);

    IReadOnlyList<UserInfo> IUserDirectory.All() => _snapshot.Users;

    public IReadOnlyList<UserInfo> WithRole(string roleCode) =>
        [.. _snapshot.Users.Where(user => user.IsActive && user.HasRole(roleCode))];

    /// <summary>
    /// The people assigned to this object by name. «Усі об'єкти» is not an assignment to each (owner's decision
    /// 2026-09-28): an administrator who may act anywhere is not reminded about every site.
    /// </summary>
    public IReadOnlyList<UserInfo> AssignedTo(long objectId) =>
        [.. _snapshot.Users.Where(user => user.IsActive && user.IsAssignedTo(objectId))];

    ObjectInfo? IObjectDirectory.FindById(long objectId) => _snapshot.ObjectById(objectId);

    public ObjectInfo? FindByCode(string code) => _snapshot.ObjectByCode(code);

    public ObjectInfo? FindByName(string name) => _snapshot.ObjectByName(name);

    public IReadOnlyList<ObjectInfo> Active() => [.. _snapshot.Objects.Where(static item => item.IsActive)];

    IReadOnlyList<ObjectInfo> IObjectDirectory.All() => _snapshot.Objects;

    public IReadOnlyList<ObjectInfo> ForUser(long userId) =>
        _snapshot.UserById(userId) is { } user
            ? [.. _snapshot.Objects.Where(item => item.IsActive && user.CanUseObject(item.Id))]
            : [];

    private sealed record UserRow(
        long Id,
        string FullName,
        string? Phone,
        long? TgUserId,
        string? TgUsername,
        string Lang,
        bool IsActive,
        DateTimeOffset? BotBlockedAt,
        List<string> Roles,
        List<long> ObjectIds,
        bool AllObjects);

    private sealed record ObjectRow(long Id, string Code, string Name, string Status, string? DriveFolderId, List<long> ForemanIds);

    public void Dispose() => _reloads.Dispose();
}
