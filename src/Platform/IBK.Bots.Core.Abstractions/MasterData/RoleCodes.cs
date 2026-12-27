namespace IBK.Bots.Core.Abstractions.MasterData;

/// <summary>
/// The roles of the platform (DB_SCHEMA §1.2 <c>core.roles</c>), global across every bot and module. Roles are data:
/// these are the seeded rows, an admin may not invent new ones. A person may hold several — an administrator who also
/// works as a foreman and an estimator — and the admin panel sets them (owner's decision 2026-09-28, which replaced
/// part 18's one-role rule).
/// </summary>
public static class RoleCodes
{
    /// <summary>Site foreman: submits expenses, staffing and material requests for his own objects.</summary>
    public const string Foreman = "foreman";

    /// <summary>Office — the estimator («кошторисник»): reviews invoices, approvals and the matching questions.</summary>
    public const string Office = "office";

    /// <summary>Administrator: people, objects, settings, reminders, logs.</summary>
    public const string Admin = "admin";

    public static IReadOnlyList<string> All { get; } = [Foreman, Office, Admin];

    /// <summary>The roles the admin panel offers, in the order it lists them.</summary>
    public static IReadOnlyList<string> Assignable { get; } = [Foreman, Office, Admin];

    public static bool IsKnown(string? code) => code is not null && All.Contains(code, StringComparer.Ordinal);

    /// <summary>Resource key of the role's display name.</summary>
    public static string NameKey(string code) => $"role.{code}.name";
}

/// <summary>The interface languages (DB_SCHEMA §1.2 <c>users.lang</c>); Ukrainian is the neutral culture.</summary>
public static class Languages
{
    public const string Ukrainian = "uk";
    public const string English = "en";
    public const string Russian = "ru";

    public static IReadOnlyList<string> All { get; } = [Ukrainian, English, Russian];

    public static bool IsSupported(string? code) => code is not null && All.Contains(code, StringComparer.Ordinal);

    /// <summary>The language to use when the person has not chosen one.</summary>
    public const string Default = Ukrainian;
}
