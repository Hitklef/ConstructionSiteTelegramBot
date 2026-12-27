namespace IBK.Bots.Core.Abstractions.Configuration;

/// <summary>
/// <c>Backup</c> (plan/21): nightly <c>pg_dump</c> at <see cref="Time"/> Kyiv time, daily copies kept
/// <see cref="KeepDays"/> days, encrypted weekly copies kept <see cref="KeepWeeks"/> weeks. <see cref="Key"/> is the AES-256 key
/// (base64, 32 bytes); without it the encrypted off-site copy is skipped with a warning.
/// </summary>
public sealed class BackupOptions
{
    public const string SectionName = ConfigurationSections.Backup;

    [Secret]
    public string Key { get; set; } = string.Empty;

    /// <summary>Time of day (Kyiv, HH:mm) after which the daily backup runs.</summary>
    public string Time { get; set; } = "02:30";

    public int KeepDays { get; set; } = 14;

    public int KeepWeeks { get; set; } = 8;

    public bool HasKey => !string.IsNullOrWhiteSpace(Key);
}
