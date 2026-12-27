namespace IBK.Bots.Core.Abstractions;

/// <summary>
/// The module codes of this solution (DB_SCHEMA §1.1 <c>core.modules</c>): the key of everything module-scoped —
/// bot instance configuration (<c>Bots:Instances:&lt;name&gt;:Modules</c>), settings, drafts, logs, reports.
/// <see cref="Core"/> is the hidden pseudo-module for platform-level rows (main menu, service reports).
/// </summary>
public static class ModuleCodes
{
    public const string Core = "core";
    public const string Expenses = "expenses";
    public const string Staffing = "staffing";
    public const string Materials = "materials";
    public const string Office = "office";
    public const string Admin = "admin";

    /// <summary>Every module code, in the order the registry is seeded.</summary>
    public static IReadOnlyList<string> All { get; } = [Core, Expenses, Staffing, Materials, Office, Admin];

    /// <summary>Modules a foreman or office user can see; <see cref="Core"/> is hidden.</summary>
    public static IReadOnlyList<string> Visible { get; } = [Expenses, Staffing, Materials, Office, Admin];

    public static bool IsKnown(string? code) =>
        code is not null && All.Contains(code, StringComparer.Ordinal);

    public static bool IsHidden(string code) => code == Core;

    /// <summary>Resource key of the module's display name (localised in Core, part 07).</summary>
    public static string NameKey(string code) => $"module.{code}.name";
}
