using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Files;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Notifications;
using IBK.Bots.Testing.Database;

namespace IBK.Bots.Core.Tests.Files;

/// <summary>
/// The upload job (plan/12 §4, §7 A1–A2): the right folder and the right name on Drive, honest retries when Drive is
/// down, one incident per outage, and a file that is never lost between the buffer and Telegram.
/// </summary>
public sealed class FileUploadJobTests
{
    /// <summary>A1 (local half): the file lands under <c>&lt;root&gt;/&lt;Модуль&gt;/&lt;Код — назва&gt;/&lt;YYYY-MM&gt;/&lt;date&gt;_&lt;subject&gt;_p1.jpg</c>.</summary>
    [DatabaseFact]
    public async Task ThePhotoLandsInTheObjectsMonthFolderUnderItsBusinessNameAsync()
    {
        await using FilesHarness harness = await FilesHarness.StartAsync(nameof(ThePhotoLandsInTheObjectsMonthFolderUnderItsBusinessNameAsync));
        FileRef file = await harness.RegisterAsync(harness.Photo(), bytes: 3000);

        await harness.RunUploadAsync(file.Id);

        Assert.Equal(["root/Витрати/SON — Сонячний/2026-09/2026-09-18_exp-000123_p1.jpg"], harness.Drive.FilePaths);
        FileRef uploaded = (await harness.Files.GetAsync(file.Id))!;
        Assert.Equal(UploadStatuses.Uploaded, uploaded.UploadStatus);
        Assert.Equal("file-4", uploaded.DriveFileId);
        Assert.Equal("https://drive.google.com/file/d/file-4/view", uploaded.Link);
        Assert.Equal(harness.Clock.UtcNow, uploaded.UploadedAt);
        Assert.Equal(3000, harness.Drive.BytesOf(uploaded.DriveFileId!));
        // The local copy stays for the buffer period; the cleanup job is the only thing that removes it.
        Assert.True(File.Exists(uploaded.LocalPath!));
        Assert.True(harness.ServiceState.IsHealthy(Dependencies.Drive));

        // A second page of the same document reuses every folder from memory: the only call Drive sees is the upload.
        int callsBefore = harness.Drive.Calls;
        FileRef page2 = await harness.RegisterAsync(harness.Photo(uniqueId: "AQADunique9", pageNo: 2));
        await harness.RunUploadAsync(page2.Id);
        Assert.Equal(callsBefore + 1, harness.Drive.Calls);
        Assert.Equal(2, harness.Drive.FilePaths.Count);
        Assert.EndsWith("/2026-09-18_exp-000123_p2.jpg", harness.Drive.FilePaths[1], StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task AFileWithoutAnObjectAndAReportGoWhereThePlanSaysAsync()
    {
        await using FilesHarness harness = await FilesHarness.StartAsync(nameof(AFileWithoutAnObjectAndAReportGoWhereThePlanSaysAsync));
        FileRef loose = await harness.RegisterAsync(harness.Photo(uniqueId: "AQADloose") with { ObjectId = null });
        using MemoryStream pdf = new(FilesHarness.Content(500));
        FileRef report = (await harness.Files.RegisterAsync(
            new NewFile(ModuleCodes.Materials, FileKinds.ReportPdf, "application/pdf", "materials-monthly", PageNo: 0, Date: new DateOnly(2026, 8, 31)),
            pdf)).Value.File;

        await harness.RunUploadAsync(loose.Id);
        await harness.RunUploadAsync(report.Id);

        Assert.Equal(
            ["root/Витрати/2026-09/2026-09-18_exp-000123_p1.jpg", "root/Звіти/Матеріали/2026-08/2026-08-31_materials-monthly.pdf"],
            harness.Drive.FilePaths);
    }

    /// <summary>A2: Drive is down for a while — the row stays, the job fails and is retried, one incident, then it completes and the state is restored.</summary>
    [DatabaseFact]
    public async Task AnOutageIsOneIncidentAndTheUploadCompletesAfterItAsync()
    {
        await using FilesHarness harness = await FilesHarness.StartAsync(nameof(AnOutageIsOneIncidentAndTheUploadCompletesAfterItAsync));
        FileRef first = await harness.RegisterAsync(harness.Photo(uniqueId: "AQADa"));
        FileRef second = await harness.RegisterAsync(harness.Photo(uniqueId: "AQADb", pageNo: 2));
        harness.Drive.Failure = new AppError(FileCodes.DriveUnavailable, ErrorLevel.Error, "Drive files.list: HTTP 503");

        // Attempt 1 of both: both reach Drive and fail — the breaker only opens after five failures in a row (part 24;
        // Security.Tests proves that) — the state is degraded from the first one, and it is one incident, not two.
        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.RunUploadAsync(first.Id, attempt: 1));
        int callsAfterFirst = harness.Drive.Calls;
        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.RunUploadAsync(second.Id, attempt: 1));
        Assert.True(harness.Drive.Calls > callsAfterFirst, "the second upload should still have tried Drive");

        Assert.False(harness.ServiceState.IsHealthy(Dependencies.Drive));
        Assert.Equal(UploadStatuses.Buffered, (await harness.Files.GetAsync(first.Id))!.UploadStatus);
        Assert.Single(harness.Platform.Monitoring.Messages, static message => message.Definition.Code == CoreEvents.DriveUnavailable);

        // Ten minutes later Drive is still down: another failed attempt, no second incident.
        harness.Clock.Advance(TimeSpan.FromMinutes(10));
        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.RunUploadAsync(first.Id, attempt: 2));
        Assert.Single(harness.Platform.Monitoring.Messages, static message => message.Definition.Code == CoreEvents.DriveUnavailable);

        // Drive is back: the next attempts complete, the dependency is restored.
        harness.Drive.Failure = null;
        harness.Clock.Advance(TimeSpan.FromMinutes(5));
        await harness.RunUploadAsync(first.Id, attempt: 3);
        await harness.RunUploadAsync(second.Id, attempt: 2);

        Assert.True(harness.ServiceState.IsHealthy(Dependencies.Drive));
        Assert.Equal(2, harness.Drive.Uploads);
        Assert.Equal(UploadStatuses.Uploaded, (await harness.Files.GetAsync(first.Id))!.UploadStatus);
        Assert.Equal(UploadStatuses.Uploaded, (await harness.Files.GetAsync(second.Id))!.UploadStatus);

        // And the next outage is a new incident.
        harness.Drive.Failure = new AppError(FileCodes.DriveUnavailable, ErrorLevel.Error, "Drive files.list: HTTP 502");
        FileRef third = await harness.RegisterAsync(harness.Photo(uniqueId: "AQADc", pageNo: 3));
        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.RunUploadAsync(third.Id));
        Assert.Equal(2, harness.Platform.Monitoring.Messages.Count(static message => message.Definition.Code == CoreEvents.DriveUnavailable));
    }

    [DatabaseFact]
    public async Task TheLastAttemptMarksTheFileFailedAsync()
    {
        await using FilesHarness harness = await FilesHarness.StartAsync(nameof(TheLastAttemptMarksTheFileFailedAsync));
        FileRef file = await harness.RegisterAsync(harness.Photo());
        harness.Drive.Failure = new AppError(FileCodes.DriveRejected, ErrorLevel.Error, "Drive files.create refused with HTTP 404: root folder not found");

        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.RunUploadAsync(file.Id, attempt: JobRetries.MaximumAttempts));

        FileRef failed = (await harness.Files.GetAsync(file.Id))!;
        Assert.Equal(UploadStatuses.Failed, failed.UploadStatus);
        Assert.True(File.Exists(failed.LocalPath!)); // the only copy there is stays
        Assert.Contains("HTTP 404", harness.Platform.Monitoring.Messages.Single(static message => message.Definition.Code == CoreEvents.DriveUnavailable).Text, StringComparison.Ordinal);
    }

    [DatabaseFact]
    public async Task AnUnconfiguredDriveLeavesTheFileInTheBufferWithoutFailingAsync()
    {
        await using FilesHarness harness = await FilesHarness.StartAsync(nameof(AnUnconfiguredDriveLeavesTheFileInTheBufferWithoutFailingAsync), rootFolderId: "");
        FileRef file = await harness.RegisterAsync(harness.Photo());

        await harness.RunUploadAsync(file.Id);

        Assert.Equal(UploadStatuses.Buffered, (await harness.Files.GetAsync(file.Id))!.UploadStatus);
        Assert.Equal(0, harness.Drive.Calls);
        Assert.Empty(harness.Platform.Monitoring.Messages);
        Assert.True(harness.ServiceState.IsHealthy(Dependencies.Drive));
    }

    /// <summary>The buffer is gone and Telegram does not have the file either: the row is <c>failed</c> and the group hears why; nothing throws in a loop.</summary>
    [DatabaseFact]
    public async Task ALostBufferThatTelegramCannotReplaceIsReportedNotRetriedAsync()
    {
        await using FilesHarness harness = await FilesHarness.StartAsync(nameof(ALostBufferThatTelegramCannotReplaceIsReportedNotRetriedAsync));
        FileRef file = await harness.RegisterAsync(harness.Photo());
        File.Delete(file.LocalPath!);

        await harness.RunUploadAsync(file.Id);

        Assert.Equal(UploadStatuses.Failed, (await harness.Files.GetAsync(file.Id))!.UploadStatus);
        Assert.Single(harness.Platform.Monitoring.Messages, static message => message.Definition.Code == CoreEvents.FileUploadFailed);
        Assert.Equal(0, harness.Drive.Uploads);
    }

    [DatabaseFact]
    public async Task RenamingAnUploadedFileRenamesItOnDriveThroughTheJobAsync()
    {
        await using FilesHarness harness = await FilesHarness.StartAsync(nameof(RenamingAnUploadedFileRenamesItOnDriveThroughTheJobAsync));
        FileRef file = await harness.RegisterAsync(harness.Photo(subject: "D-00012"));
        await harness.RunUploadAsync(file.Id);

        Result renamed = await harness.Files.RenameAsync(file.Id, "РН-4512_Будпостач");
        Assert.True(renamed.IsSuccess);
        // The rename queued a second job for the file (the first one is still in the queue here because the test ran the handler by hand).
        Assert.Equal(2, await harness.ScheduledUploadsAsync(file.Id));
        await harness.RunUploadAsync(file.Id, rename: true);

        Assert.Equal(["root/Витрати/SON — Сонячний/2026-09/2026-09-18_РН-4512_Будпостач_p1.jpg"], harness.Drive.FilePaths);
        Assert.Equal(1, harness.Drive.Uploads);
    }
}
