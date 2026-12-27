using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Files;

namespace IBK.Bots.Testing;

/// <summary>
/// Google Drive as the platform sees it, in memory (plan/12 §9): folders with parents, files with names, and a switch
/// that makes every call fail the way an outage or a bad configuration would. A test reads the tree back as paths —
/// <c>root/Витрати/SON — Сонячний/2026-09/2026-09-18_exp-000123_p1.jpg</c> — which is the whole point of part 12.
/// </summary>
public sealed class FakeDrive : IDrive
{
    private readonly Lock _gate = new();
    private readonly List<Entry> _entries = [];
    private int _sequence;

    public string RootFolderId { get; set; } = "root";

    public bool IsConfigured => RootFolderId.Length > 0;

    /// <summary>When set, every call fails with it — <c>FileCodes.DriveUnavailable</c> for an outage, <c>DriveRejected</c> for a misconfiguration.</summary>
    public AppError? Failure { get; set; }

    /// <summary>How many calls reached "Drive", failed or not.</summary>
    public int Calls { get; private set; }

    /// <summary>How many uploads succeeded.</summary>
    public int Uploads { get; private set; }

    /// <summary>The files, as <c>root/…/name</c> paths, in upload order.</summary>
    public IReadOnlyList<string> FilePaths
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries.Where(static entry => !entry.IsFolder).Select(PathOf)];
            }
        }
    }

    /// <summary>The folders, as <c>root/…</c> paths.</summary>
    public IReadOnlyList<string> FolderPaths
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries.Where(static entry => entry.IsFolder).Select(PathOf)];
            }
        }
    }

    public Task<Result<string?>> FindFolderAsync(string parentId, string name, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            Calls++;
            if (Failure is { } failure)
            {
                return Task.FromResult<Result<string?>>(failure);
            }

            Entry? folder = _entries.FirstOrDefault(entry => entry.IsFolder && entry.ParentId == parentId && entry.Name == name);
            return Task.FromResult<Result<string?>>(folder?.Id);
        }
    }

    public Task<Result<string>> CreateFolderAsync(string parentId, string name, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            Calls++;
            if (Failure is { } failure)
            {
                return Task.FromResult<Result<string>>(failure);
            }

            Entry folder = new(NextId("folder"), name, parentId, IsFolder: true, Bytes: 0);
            _entries.Add(folder);
            return Task.FromResult<Result<string>>(folder.Id);
        }
    }

    public async Task<Result<DriveUploadResult>> UploadAsync(DriveUploadRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        long bytes = 0;
        byte[] buffer = new byte[16 * 1024];
        int read;
        while ((read = await request.Content.ReadAsync(buffer, cancellationToken)) > 0)
        {
            bytes += read;
        }

        lock (_gate)
        {
            Calls++;
            if (Failure is { } failure)
            {
                return failure;
            }

            Entry file = new(NextId("file"), request.Name, request.ParentId, IsFolder: false, bytes);
            _entries.Add(file);
            Uploads++;
            return new DriveUploadResult(file.Id, DriveUploadResult.LinkFor(file.Id));
        }
    }

    public Task<Result> RenameAsync(string fileId, string name, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            Calls++;
            if (Failure is { } failure)
            {
                return Task.FromResult(Result.Fail(failure));
            }

            int index = _entries.FindIndex(entry => entry.Id == fileId);
            if (index < 0)
            {
                return Task.FromResult(Result.Fail(new AppError("files.drive_rejected", ErrorLevel.Error, $"Drive files.update refused with HTTP 404: no file {fileId}")));
            }

            _entries[index] = _entries[index] with { Name = name };
            return Task.FromResult(Result.Ok());
        }
    }

    /// <summary>The size Drive holds for a file, by its id.</summary>
    public long BytesOf(string fileId)
    {
        lock (_gate)
        {
            return _entries.First(entry => entry.Id == fileId).Bytes;
        }
    }

    private string PathOf(Entry entry)
    {
        List<string> parts = [entry.Name];
        string? parent = entry.ParentId;
        while (parent is not null && parent != RootFolderId)
        {
            Entry? folder = _entries.FirstOrDefault(candidate => candidate.Id == parent);
            if (folder is null)
            {
                parts.Insert(0, "?" + parent);
                break;
            }

            parts.Insert(0, folder.Name);
            parent = folder.ParentId;
        }

        parts.Insert(0, RootFolderId);
        return string.Join('/', parts);
    }

    private string NextId(string prefix) => prefix + "-" + (++_sequence).ToString(CultureInfo.InvariantCulture);

    private sealed record Entry(string Id, string Name, string ParentId, bool IsFolder, long Bytes);
}
