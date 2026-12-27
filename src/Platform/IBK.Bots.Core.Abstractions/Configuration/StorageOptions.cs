namespace IBK.Bots.Core.Abstractions.Configuration;

/// <summary><c>Storage</c>: where the process keeps its files (photo buffer, report files, backups) — <c>/data</c> in the container.</summary>
public sealed class StorageOptions
{
    public const string SectionName = ConfigurationSections.Storage;

    /// <summary>Root directory for all runtime files.</summary>
    public string DataDirectory { get; set; } = "data";
}
