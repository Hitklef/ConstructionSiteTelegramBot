using System.Collections.Frozen;
using IBK.Bots.Core.Abstractions.MasterData;

namespace IBK.Bots.Core.MasterData;

/// <summary>
/// The people and objects of the platform as one immutable object (ARCHITECTURE §2, R10): built once per reload from
/// four small tables and then read without a lock, so the tap → screen path never waits for the database. A change
/// produces a new snapshot that replaces this one atomically; readers in flight keep the old one and are consistent.
/// </summary>
public sealed class MasterDataSnapshot
{
    /// <summary>The snapshot a process has before its first load: everybody is unknown, nothing is offered.</summary>
    public static MasterDataSnapshot Empty { get; } = new([], []);

    private readonly FrozenDictionary<long, UserInfo> _usersById;
    private readonly FrozenDictionary<long, UserInfo> _usersByTelegramId;
    private readonly FrozenDictionary<string, UserInfo> _usersByPhone;
    private readonly FrozenDictionary<long, ObjectInfo> _objectsById;
    private readonly FrozenDictionary<string, ObjectInfo> _objectsByCode;
    private readonly FrozenDictionary<string, ObjectInfo> _objectsByName;

    public MasterDataSnapshot(IReadOnlyList<UserInfo> users, IReadOnlyList<ObjectInfo> objects)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(objects);

        Users = [.. users.OrderBy(static user => user.FullName, StringComparer.CurrentCulture)];
        Objects = [.. objects.OrderBy(static item => item.Name, StringComparer.CurrentCulture)];
        _usersById = Users.ToFrozenDictionary(static user => user.Id);
        _usersByTelegramId = Users.Where(static user => user.TelegramUserId is not null).ToFrozenDictionary(static user => user.TelegramUserId!.Value);
        _usersByPhone = Users.Where(static user => user.Phone is not null).ToFrozenDictionary(static user => user.Phone!, StringComparer.Ordinal);
        _objectsById = Objects.ToFrozenDictionary(static item => item.Id);
        _objectsByCode = Objects.ToFrozenDictionary(static item => item.Code, StringComparer.OrdinalIgnoreCase);
        // Names compare as people compare them — case and repeated spaces aside — the way the panel refuses a second
        // «Липки» (ObjectAdministration). Two rows from before that rule may still share one; the first one wins.
        _objectsByName = Objects.GroupBy(static item => ObjectAdministration.Normalised(item.Name), StringComparer.OrdinalIgnoreCase)
            .ToFrozenDictionary(static group => group.Key, static group => group.First(), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Everyone, in name order.</summary>
    public IReadOnlyList<UserInfo> Users { get; }

    /// <summary>Every object, archived included, in name order.</summary>
    public IReadOnlyList<ObjectInfo> Objects { get; }

    public UserInfo? UserById(long id) => _usersById.GetValueOrDefault(id);

    public UserInfo? UserByTelegramId(long telegramUserId) => _usersByTelegramId.GetValueOrDefault(telegramUserId);

    /// <summary>The person with this phone in any spelling; unknown spellings simply do not match.</summary>
    public UserInfo? UserByPhone(string phone) =>
        PhoneNumber.TryNormalise(phone, out string normalised) ? _usersByPhone.GetValueOrDefault(normalised) : null;

    public ObjectInfo? ObjectById(long id) => _objectsById.GetValueOrDefault(id);

    public ObjectInfo? ObjectByCode(string code) => _objectsByCode.GetValueOrDefault(code);

    public ObjectInfo? ObjectByName(string name) => _objectsByName.GetValueOrDefault(ObjectAdministration.Normalised(name));
}
