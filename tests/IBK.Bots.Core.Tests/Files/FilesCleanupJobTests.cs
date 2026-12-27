using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Files;
using IBK.Bots.Testing.Database;

namespace IBK.Bots.Core.Tests.Files;

/// <summary>A3 (plan/12 §7): the buffer is cleaned seven days after the upload, and never for a file that has no other copy.</summary>
public sealed class FilesCleanupJobTests
{
    [DatabaseFact]
    public async Task OnlyUploadedCopiesOlderThanTheKeepPeriodLeaveTheDiskAsync()
    {
        await using FilesHarness harness = await FilesHarness.StartAsync(nameof(OnlyUploadedCopiesOlderThanTheKeepPeriodLeaveTheDiskAsync));

        FileRef oldUploaded = await harness.RegisterAsync(harness.Photo(uniqueId: "AQADold"));
        FileRef freshUploaded = await harness.RegisterAsync(harness.Photo(uniqueId: "AQADfresh", pageNo: 2));
        FileRef stillBuffered = await harness.RegisterAsync(harness.Photo(uniqueId: "AQADbuffered", pageNo: 3));
        FileRef failed = await harness.RegisterAsync(harness.Photo(uniqueId: "AQADfailed", pageNo: 4));
        await harness.RunUploadAsync(oldUploaded.Id);
        await harness.RunUploadAsync(freshUploaded.Id);
        await harness.Store.MarkFailedAsync(failed.Id, CancellationToken.None);
        await harness.AgeUploadAsync(oldUploaded.Id, TimeSpan.FromDays(8));
        await harness.AgeUploadAsync(freshUploaded.Id, TimeSpan.FromDays(6));
        await harness.AgeRowAsync(stillBuffered.Id, TimeSpan.FromDays(30));
        await harness.AgeRowAsync(failed.Id, TimeSpan.FromDays(30));

        await harness.CleanupJob.RunAsync(JobContext.None, CancellationToken.None);

        // The old uploaded copy is gone from the disk and the row says so; the Drive link stays.
        FileRef cleaned = (await harness.Files.GetAsync(oldUploaded.Id))!;
        Assert.Null(cleaned.LocalPath);
        Assert.Equal(UploadStatuses.Uploaded, cleaned.UploadStatus);
        Assert.NotNull(cleaned.Link);
        Assert.False(File.Exists(oldUploaded.LocalPath!));

        // Six days is not seven; buffered and failed are the only copies there are.
        Assert.True(File.Exists(freshUploaded.LocalPath!));
        Assert.True(File.Exists(stillBuffered.LocalPath!));
        Assert.True(File.Exists(failed.LocalPath!));
        Assert.NotNull((await harness.Files.GetAsync(freshUploaded.Id))!.LocalPath);

        // And the two that never made it are queued again — once for today.
        Assert.Equal(2, await harness.ScheduledUploadsAsync(stillBuffered.Id));
        Assert.Equal(2, await harness.ScheduledUploadsAsync(failed.Id));
        await harness.CleanupJob.RunAsync(JobContext.None, CancellationToken.None);
        Assert.Equal(2, await harness.ScheduledUploadsAsync(failed.Id));
    }

    [DatabaseFact]
    public async Task NothingIsRequeuedWhileDriveIsNotConfiguredAsync()
    {
        await using FilesHarness harness = await FilesHarness.StartAsync(nameof(NothingIsRequeuedWhileDriveIsNotConfiguredAsync), rootFolderId: "");
        FileRef file = await harness.RegisterAsync(harness.Photo());
        await harness.AgeRowAsync(file.Id, TimeSpan.FromDays(3));

        await harness.CleanupJob.RunAsync(JobContext.None, CancellationToken.None);

        Assert.Equal(1, await harness.ScheduledUploadsAsync(file.Id));
        Assert.True(File.Exists(file.LocalPath!));
    }
}
