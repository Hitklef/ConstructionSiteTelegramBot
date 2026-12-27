using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Files;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Files;
using IBK.Bots.Testing.Database;

namespace IBK.Bots.Core.Tests.Files;

/// <summary>
/// Registering a file (plan/12 §4): what a tap pays for, and what it gets back — a row, a copy on disk, a queued
/// upload, and the same answer twice for the same photo (A4).
/// </summary>
public sealed class FilesServiceTests
{
    [DatabaseFact]
    public async Task RegisteringStreamsTheFileToTheBufferAndQueuesTheUploadAsync()
    {
        await using FilesHarness harness = await FilesHarness.StartAsync(nameof(RegisteringStreamsTheFileToTheBufferAndQueuesTheUploadAsync));

        FileRef file = await harness.RegisterAsync(harness.Photo(), bytes: 4096);

        Assert.Equal(UploadStatuses.Buffered, file.UploadStatus);
        Assert.Equal(4096, file.Bytes);
        Assert.Equal("image/jpeg", file.Mime);
        Assert.Equal(harness.Site.Id, file.ObjectId);
        Assert.Equal(harness.Foreman.Id, file.CreatedBy);
        Assert.Equal(new DateOnly(2026, 9, 18), file.Date);
        Assert.Equal("exp-000123", file.SubjectLabel);
        Assert.Null(file.Link);

        // The copy is where the plan says, named by Telegram's id and the media type — never by anything the sender chose.
        Assert.Equal(Path.Combine(harness.InboxDirectory, "AQADunique1.jpg"), file.LocalPath);
        Assert.Equal(FilesHarness.Content(4096), await File.ReadAllBytesAsync(file.LocalPath!));

        // One upload job, nothing touched Drive.
        Assert.Equal(1, await harness.ScheduledUploadsAsync(file.Id));
        Assert.Equal(0, harness.Drive.Calls);

        // And the module can find it again three ways.
        Assert.Equal(file, await harness.Files.GetAsync(file.Id));
        Assert.Equal(file, await harness.Files.FindByTelegramUniqueIdAsync("AQADunique1"));
        Assert.Equal([file.Id], (await harness.Files.ForSubjectAsync("submission", 1)).Select(static row => row.Id));
    }

    /// <summary>A4: the same Telegram file twice is one row, and the second caller is told so without the bytes being read.</summary>
    [DatabaseFact]
    public async Task TheSamePhotoTwiceIsOneRowAsync()
    {
        await using FilesHarness harness = await FilesHarness.StartAsync(nameof(TheSamePhotoTwiceIsOneRowAsync));

        FileRef first = await harness.RegisterAsync(harness.Photo());

        using UnreadableStream again = new();
        Result<FileRegistration> second = await harness.Files.RegisterAsync(harness.Photo(subject: "something-else"), again);

        Assert.True(second.IsSuccess);
        Assert.False(second.Value.IsNew);
        Assert.Equal(first.Id, second.Value.File.Id);
        Assert.Equal("exp-000123", second.Value.File.SubjectLabel);
        Assert.False(again.WasRead);
        Assert.Equal(1, await harness.ScheduledUploadsAsync(first.Id));
    }

    [DatabaseFact]
    public async Task ADownloadedFileIsMovedIntoTheBufferAsync()
    {
        await using FilesHarness harness = await FilesHarness.StartAsync(nameof(ADownloadedFileIsMovedIntoTheBufferAsync));
        string downloaded = Path.Combine(harness.DataDirectory, "somewhere", "AQADunique2");
        Directory.CreateDirectory(Path.GetDirectoryName(downloaded)!);
        await File.WriteAllBytesAsync(downloaded, FilesHarness.Content(100));

        Result<FileRegistration> registered = await harness.Files.RegisterAsync(harness.Photo(uniqueId: "AQADunique2"), downloaded);

        Assert.True(registered.IsSuccess, registered.Error?.ToString());
        Assert.Equal(Path.Combine(harness.InboxDirectory, "AQADunique2.jpg"), registered.Value.File.LocalPath);
        Assert.Equal(100, registered.Value.File.Bytes);
        Assert.False(File.Exists(downloaded));
        Assert.True(File.Exists(registered.Value.File.LocalPath!));
    }

    /// <summary>SECURITY §4: below <c>storage.min_free_mb_for_photos</c> a photo is refused before any byte is read, and the group hears once.</summary>
    [DatabaseFact]
    public async Task PhotosAreRefusedWhenTheDiskIsNearlyFullAsync()
    {
        await using FilesHarness harness = await FilesHarness.StartAsync(nameof(PhotosAreRefusedWhenTheDiskIsNearlyFullAsync));
        // More than any disk has: int.MaxValue MB.
        await harness.Platform.SettingsAdministration.SetGlobalAsync(FilesService.MinFreeSetting, int.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture), actorUserId: null);
        await harness.Platform.ReloadAsync();

        Result room = harness.Files.CheckStorage();
        Assert.False(room.IsSuccess);
        Assert.Equal(FileCodes.DiskFull, room.Error!.Code);

        using UnreadableStream content = new();
        Result<FileRegistration> refused = await harness.Files.RegisterAsync(harness.Photo(), content);
        Assert.False(refused.IsSuccess);
        Assert.Equal(FileCodes.DiskFull, refused.Error!.Code);
        Assert.False(content.WasRead);
        Assert.Null(await harness.Files.FindByTelegramUniqueIdAsync("AQADunique1"));

        // A report the platform renders is not a photo: it is still taken in.
        using MemoryStream report = new(FilesHarness.Content(10));
        Result<FileRegistration> rendered = await harness.Files.RegisterAsync(
            new NewFile(ModuleCodes.Expenses, FileKinds.ReportPdf, "application/pdf", "expenses-monthly", PageNo: 0),
            report);
        Assert.True(rendered.IsSuccess, rendered.Error?.ToString());

        // The monitoring group was told once, however many photos were refused.
        harness.Files.CheckStorage();
        await Task.Delay(200);
        Assert.Single(harness.Platform.Monitoring.Messages, static message => message.Definition.Code == CoreEvents.StorageLow);
    }

    [DatabaseFact]
    public async Task RenamingABufferedFileChangesTheNameItWillGetAsync()
    {
        await using FilesHarness harness = await FilesHarness.StartAsync(nameof(RenamingABufferedFileChangesTheNameItWillGetAsync));
        FileRef file = await harness.RegisterAsync(harness.Photo(subject: "D-00012"));

        Result renamed = await harness.Files.RenameAsync(file.Id, "РН-4512_Будпостач", pageNo: 2);

        Assert.True(renamed.IsSuccess);
        FileRef after = (await harness.Files.GetAsync(file.Id))!;
        Assert.Equal("РН-4512_Будпостач", after.SubjectLabel);
        Assert.Equal(2, after.PageNo);
        // Nothing on Drive yet, so nothing more to queue than the upload itself.
        Assert.Equal(1, await harness.ScheduledUploadsAsync(file.Id));

        Result missing = await harness.Files.RenameAsync(999_999, "x");
        Assert.Equal(FileCodes.NotFound, missing.Error!.Code);
    }

    [DatabaseFact]
    public async Task AFileNeedsAKnownModuleAndKindAsync()
    {
        await using FilesHarness harness = await FilesHarness.StartAsync(nameof(AFileNeedsAKnownModuleAndKindAsync));
        using MemoryStream content = new(FilesHarness.Content(10));

        ArgumentException noModule = await Assert.ThrowsAsync<ArgumentException>(() => harness.Files.RegisterAsync(harness.Photo() with { ModuleCode = "nowhere" }, content));
        ArgumentException noKind = await Assert.ThrowsAsync<ArgumentException>(() => harness.Files.RegisterAsync(harness.Photo() with { Kind = "selfie" }, content));

        Assert.Contains("module", noModule.Message, StringComparison.Ordinal);
        Assert.Contains("kind", noKind.Message, StringComparison.Ordinal);
        Assert.Null(await harness.Files.FindByTelegramUniqueIdAsync("AQADunique1"));
    }

    /// <summary>A stream that fails the test if anything reads it.</summary>
    private sealed class UnreadableStream : Stream
    {
        public bool WasRead { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            WasRead = true;
            return 0;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
