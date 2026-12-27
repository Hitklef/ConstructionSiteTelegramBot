using System.Globalization;
using System.Text.Json;

namespace IBK.Bots.Core.Abstractions.MasterData;

/// <summary>The value types a setting may have (DB_SCHEMA §1.3 <c>settings.value_type</c>).</summary>
public static class SettingValueTypes
{
    public const string Bool = "bool";
    public const string WholeNumber = "int";
    public const string Numeric = "decimal";
    public const string Time = "time";
    public const string Text = "text";
    public const string Json = "json";

    public static IReadOnlyList<string> All { get; } = [Bool, WholeNumber, Numeric, Time, Text, Json];

    /// <summary>
    /// How numbers are written in the settings table: a sign, digits and a dot. Group separators are deliberately not
    /// allowed — with the invariant culture <c>0,80</c> would parse as eighty, and a confidence threshold of 80 instead
    /// of 0.8 is exactly the kind of silent damage a settings tier must not permit.
    /// </summary>
    public const NumberStyles DecimalStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;

    public const NumberStyles WholeNumberStyle = NumberStyles.AllowLeadingSign;

    public static bool IsKnown(string? valueType) => valueType is not null && All.Contains(valueType, StringComparer.Ordinal);

    /// <summary>Whether the text is a valid value of this type, using the invariant culture (the storage format).</summary>
    public static bool IsValid(string valueType, string? value) =>
        valueType switch
        {
            Bool => bool.TryParse(value, out _),
            WholeNumber => long.TryParse(value, WholeNumberStyle, CultureInfo.InvariantCulture, out _),
            Numeric => decimal.TryParse(value, DecimalStyle, CultureInfo.InvariantCulture, out _),
            Time => TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
            Text => value is not null,
            Json => IsJson(value),
            _ => false,
        };

    private static bool IsJson(string? value)
    {
        if (value is null)
        {
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(value);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

/// <summary>What a setting override applies to (DB_SCHEMA §1.3 <c>setting_overrides.scope_type</c>).</summary>
public static class SettingScopes
{
    /// <summary>The value applies to everyone working on one construction object.</summary>
    public const string ObjectScope = "object";

    /// <summary>The value applies to one person, wherever they work; wins over the object scope.</summary>
    public const string UserScope = "user";

    public static IReadOnlyList<string> All { get; } = [ObjectScope, UserScope];

    public static bool IsKnown(string? scope) => scope is not null && All.Contains(scope, StringComparer.Ordinal);
}

/// <summary>
/// The runtime settings tier (ARCHITECTURE §4, plan/05 §4): the few policies an admin may change without a restart.
/// Values are served from the cache and resolved <b>user → object → global</b>, so a rule set for one foreman wins over
/// the rule of his object, which wins over the platform default. Developer settings stay in <c>appsettings</c>.
/// </summary>
public interface ISettings
{
    /// <summary>The effective value for this scope; the seeded default when nothing overrides it.</summary>
    T Resolve<T>(string key, long? userId = null, long? objectId = null);

    /// <summary>The effective value as it is stored (text), for admin screens and diagnostics.</summary>
    string? ResolveRaw(string key, long? userId = null, long? objectId = null);

    /// <summary>Every known key with its definition — the admin screen's list (part 18).</summary>
    IReadOnlyList<SettingDescriptor> All();

    /// <summary>The definition of one key, or <see langword="null"/> when it is not in the catalogue.</summary>
    SettingDescriptor? Describe(string key);
}

/// <summary>One settings key as it exists in the database (DB_SCHEMA §1.3), including its overrides.</summary>
/// <param name="Key">Dotted key, e.g. <c>confirm.staffing</c>.</param>
/// <param name="ValueType">One of <see cref="SettingValueTypes"/>.</param>
/// <param name="GlobalValue">The platform-wide value.</param>
/// <param name="ModuleCode">The module this key belongs to, or <see langword="null"/> for platform keys.</param>
/// <param name="DescriptionKey">Resource key of the admin-facing description.</param>
/// <param name="IsScoped">Whether per-object and per-user overrides are allowed at all.</param>
/// <param name="Overrides">Active overrides of this key.</param>
public sealed record SettingDescriptor(
    string Key,
    string ValueType,
    string? GlobalValue,
    string? ModuleCode,
    string DescriptionKey,
    bool IsScoped,
    IReadOnlyList<SettingOverrideInfo> Overrides);

/// <summary>One active override (DB_SCHEMA §1.3 <c>setting_overrides</c>).</summary>
/// <param name="ScopeType">object / user.</param>
/// <param name="ScopeId">The object or user id.</param>
/// <param name="Value">The stored value for that scope.</param>
public sealed record SettingOverrideInfo(string ScopeType, long ScopeId, string? Value);
