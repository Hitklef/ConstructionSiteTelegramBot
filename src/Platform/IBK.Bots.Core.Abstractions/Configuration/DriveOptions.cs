namespace IBK.Bots.Core.Abstractions.Configuration;

/// <summary>
/// <c>Drive</c> (plan/12): the Google Drive that keeps the photos of all bots and the encrypted backups.
/// <see cref="CredentialsPath"/> points to the service-account JSON on the data volume (never in the image);
/// <see cref="RootFolderId"/> is the folder shared with that account. Optional: without it, files wait in the buffer.
/// </summary>
public sealed class DriveOptions
{
    public const string SectionName = ConfigurationSections.Drive;

    public string CredentialsPath { get; set; } = string.Empty;

    [Secret]
    public string RootFolderId { get; set; } = string.Empty;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(RootFolderId);
}
