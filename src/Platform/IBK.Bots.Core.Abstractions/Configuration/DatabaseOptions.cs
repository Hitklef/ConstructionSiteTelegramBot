namespace IBK.Bots.Core.Abstractions.Configuration;

/// <summary>
/// <c>Database</c>: the three PostgreSQL connection strings, one per role (ARCHITECTURE §4, SECURITY): <see cref="Migrations"/>
/// (<c>ibk_owner</c>, migrations runner, seeders, maintenance), <see cref="App"/> (<c>ibk_runtime</c>) and
/// <see cref="ReportsReadOnly"/> (<c>ibk_reports_ro</c>). All three are secrets and all three are required (part 04): without
/// them the Host has no database and exits 1 naming the missing keys.
/// </summary>
public sealed class DatabaseOptions
{
    public const string SectionName = ConfigurationSections.Database;

    [Secret]
    public string Migrations { get; set; } = string.Empty;

    [Secret]
    public string App { get; set; } = string.Empty;

    [Secret]
    public string ReportsReadOnly { get; set; } = string.Empty;

    /// <summary>True when all three connection strings are set.</summary>
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Migrations) && !string.IsNullOrWhiteSpace(App) && !string.IsNullOrWhiteSpace(ReportsReadOnly);
}
