using IBK.Bots.Core.Abstractions;

namespace IBK.Bots.Core.Files;

/// <summary>A file to put on Drive.</summary>
/// <param name="Content">Seekable, positioned at the start; the caller owns it.</param>
/// <param name="Length">How many bytes; a resumable session announces it up front.</param>
/// <param name="Name">The Drive name (<see cref="FileNaming.DriveName"/>).</param>
/// <param name="Mime">The media type.</param>
/// <param name="ParentId">The folder it goes into.</param>
public sealed record DriveUploadRequest(Stream Content, long Length, string Name, string Mime, string ParentId);

/// <summary>What Drive gave back for an upload.</summary>
/// <param name="FileId">Drive's id of the new file.</param>
/// <param name="Url">The link a person can open.</param>
public sealed record DriveUploadResult(string FileId, string Url)
{
    /// <summary>The link Drive gives every file, for when the response did not carry one.</summary>
    public static string LinkFor(string fileId) => $"https://drive.google.com/file/d/{Uri.EscapeDataString(fileId)}/view";
}

/// <summary>
/// The five things the platform does with Google Drive (plan/12 §4), and nothing else: a folder is found or made,
/// a file is put in it, a file is renamed. Failures come back as <see cref="Result"/>s with
/// <c>FileCodes.DriveUnavailable</c> (try later) or <c>FileCodes.DriveRejected</c> (fix the configuration); the
/// client never retries — the job's scheduler does, with the backoff everything else gets.
/// </summary>
public interface IDrive
{
    /// <summary><see langword="false"/> until <c>Drive:RootFolderId</c> is set; files then stay in the buffer.</summary>
    bool IsConfigured { get; }

    /// <summary>The folder everything hangs under.</summary>
    string RootFolderId { get; }

    /// <summary>The id of the folder called <paramref name="name"/> directly under <paramref name="parentId"/>, or <see langword="null"/> when there is none.</summary>
    Task<Result<string?>> FindFolderAsync(string parentId, string name, CancellationToken cancellationToken);

    Task<Result<string>> CreateFolderAsync(string parentId, string name, CancellationToken cancellationToken);

    Task<Result<DriveUploadResult>> UploadAsync(DriveUploadRequest request, CancellationToken cancellationToken);

    Task<Result> RenameAsync(string fileId, string name, CancellationToken cancellationToken);
}
