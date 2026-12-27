using System.Collections.Frozen;
using System.Globalization;
using IBK.Bots.Core.Abstractions.MasterData;

namespace IBK.Bots.Core.MasterData;

/// <summary>
/// The runtime settings as one immutable object: the global values plus the active overrides, indexed so that a
/// resolution is three dictionary lookups (user → object → global) and never a query (plan/05 §4).
/// </summary>
public sealed class SettingsSnapshot
{
    /// <summary>Before the first load: the catalogue defaults, so a process is never without a policy.</summary>
    public static SettingsSnapshot Defaults { get; } = new(
        [.. SettingsCatalogue.All.Select(static definition => new SettingDescriptor(
            definition.Key, definition.ValueType, definition.DefaultValue, definition.ModuleCode, definition.DescriptionKey, definition.IsScoped, []))]);

    private readonly FrozenDictionary<string, SettingDescriptor> _byKey;
    private readonly FrozenDictionary<(string Key, string ScopeType, long ScopeId), string?> _overrides;

    public SettingsSnapshot(IReadOnlyList<SettingDescriptor> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        Settings = [.. settings.OrderBy(static setting => setting.Key, StringComparer.Ordinal)];
        _byKey = Settings.ToFrozenDictionary(static setting => setting.Key, StringComparer.Ordinal);
        _overrides = Settings
            .SelectMany(static setting => setting.Overrides.Select(item => (Key: setting.Key, item.ScopeType, item.ScopeId, item.Value)))
            .ToFrozenDictionary(static item => (item.Key, item.ScopeType, item.ScopeId), static item => item.Value);
    }

    public IReadOnlyList<SettingDescriptor> Settings { get; }

    public SettingDescriptor? Describe(string key) => _byKey.GetValueOrDefault(key);

    /// <summary>
    /// The effective raw value: the person's override first, then the object's, then the global value — the resolution
    /// order the owner asked for, so a rule for one foreman beats the rule of his site.
    /// </summary>
    public string? Resolve(string key, long? userId, long? objectId)
    {
        if (_byKey.GetValueOrDefault(key) is not { } setting)
        {
            return null;
        }

        if (setting.IsScoped)
        {
            if (userId is { } user && _overrides.TryGetValue((key, SettingScopes.UserScope, user), out string? forUser))
            {
                return forUser;
            }

            if (objectId is { } constructionObject && _overrides.TryGetValue((key, SettingScopes.ObjectScope, constructionObject), out string? forObject))
            {
                return forObject;
            }
        }

        return setting.GlobalValue;
    }

    /// <summary>The effective value converted to <typeparamref name="T"/>; the type of the key decides how it is parsed.</summary>
    public T Resolve<T>(string key, long? userId, long? objectId)
    {
        string? raw = Resolve(key, userId, objectId);
        return Convert<T>(raw);
    }

    /// <summary>
    /// Values are stored as invariant text (DB_SCHEMA §1.3). A missing or unparsable value yields the default of
    /// <typeparamref name="T"/> rather than an exception: a policy lookup on the hot path must never take a screen down;
    /// the administration service refuses bad values long before they get here.
    /// </summary>
    public static T Convert<T>(string? raw)
    {
        Type target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        if (raw is null)
        {
            return default!;
        }

        object? value = target switch
        {
            _ when target == typeof(string) => raw,
            _ when target == typeof(bool) => bool.TryParse(raw, out bool parsed) ? parsed : null,
            _ when target == typeof(int) => int.TryParse(raw, SettingValueTypes.WholeNumberStyle, CultureInfo.InvariantCulture, out int parsed) ? parsed : null,
            _ when target == typeof(long) => long.TryParse(raw, SettingValueTypes.WholeNumberStyle, CultureInfo.InvariantCulture, out long parsed) ? parsed : null,
            _ when target == typeof(decimal) => decimal.TryParse(raw, SettingValueTypes.DecimalStyle, CultureInfo.InvariantCulture, out decimal parsed) ? parsed : null,
            _ when target == typeof(double) => double.TryParse(raw, SettingValueTypes.DecimalStyle, CultureInfo.InvariantCulture, out double parsed) ? parsed : null,
            _ when target == typeof(TimeOnly) => TimeOnly.TryParseExact(raw, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out TimeOnly parsed) ? parsed : null,
            _ when target == typeof(TimeSpan) => TimeSpan.TryParse(raw, CultureInfo.InvariantCulture, out TimeSpan parsed) ? parsed : null,
            _ => null,
        };

        return value is null ? default! : (T)value;
    }
}
