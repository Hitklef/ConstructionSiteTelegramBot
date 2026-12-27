using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Files;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Notifications;
using IBK.Bots.Core.Data.Files;
using IBK.Bots.Core.Files;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace IBK.Bots.Core.Tests.Files;

/// <summary>
/// The platform with a temporary data directory, a <see cref="FakeDrive"/> in place of Google, a clock the test moves,
/// one foreman and one object — what every test of plan/12 starts from.
/// </summary>
internal sealed class FilesHarness : IAsyncDisposable
{
    private FilesHarness(MasterDataHarness platform, string dataDirectory, FakeDrive drive, ControllableClock clock)
    {
        Platform = platform;
        DataDirectory = dataDirectory;
        Drive = drive;
        Clock = clock;
    }

    public MasterDataHarness Platform { get; }

    public string DataDirectory { get; }

    public string InboxDirectory => Path.Combine(DataDirectory, FilesService.InboxFolderName);

    public FakeDrive Drive { get; }

    public ControllableClock Clock { get; }

    public UserInfo Foreman { get; private set; } = null!;

    public ObjectInfo Site { get; private set; } = null!;

    public IFiles Files => Platform.Services.GetRequiredService<IFiles>();

    public FileStore Store => Platform.Services.GetRequiredService<FileStore>();

    public FileUploadJob UploadJob => Platform.Services.GetServices<IJobHandler>().OfType<FileUploadJob>().Single();

    public FilesCleanupJob CleanupJob => Platform.Services.GetServices<IJobHandler>().OfType<FilesCleanupJob>().Single();

    public IServiceState ServiceState => Platform.Services.GetRequiredService<IServiceState>();

    public static async Task<FilesHarness> StartAsync(string purpose, string rootFolderId = "root")
    {
        string dataDirectory = Path.Combine(Path.GetTempPath(), "ibk-files-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDirectory);
        FakeDrive drive = new() { RootFolderId = rootFolderId };
        ControllableClock clock = new(new DateTimeOffset(2026, 9, 18, 9, 0, 0, TimeSpan.Zero));

        MasterDataHarness platform = await MasterDataHarness.CreateAsync(
            purpose,
            clock: clock,
            bot: "main",
            services: services =>
            {
                services.Configure<StorageOptions>(options => options.DataDirectory = dataDirectory);
                services.AddSingleton<IDrive>(drive);
            });

        FilesHarness harness = new(platform, dataDirectory, drive, clock);
        harness.Foreman = (await platform.Users.CreateAsync(new NewUser("Петро Прораб", "+380501234567", RoleCodes.Foreman, TelegramUserId: 100), actorUserId: null)).Value;
        harness.Site = (await platform.Objects.CreateAsync(new NewObject("SON", "Сонячний"), actorUserId: harness.Foreman.Id)).Value;
        return harness;
    }

    /// <summary>A receipt photo of the foreman for the object, as a module would hand it in.</summary>
    public NewFile Photo(string uniqueId = "AQADunique1", string subject = "exp-000123", int pageNo = 1, string? subjectType = "submission", long? subjectId = 1) =>
        new(
            ModuleCodes.Expenses,
            FileKinds.Photo,
            "image/jpeg",
            subject,
            pageNo,
            ObjectId: Site.Id,
            SubjectType: subjectType,
            SubjectId: subjectId,
            CreatedBy: Foreman.Id,
            TelegramFileId: "BAAC" + uniqueId,
            TelegramFileUniqueId: uniqueId,
            CorrelationId: Guid.CreateVersion7());

    /// <summary>Registers <paramref name="bytes"/> bytes of "photo" and returns the row.</summary>
    public async Task<FileRef> RegisterAsync(NewFile file, int bytes = 2048)
    {
        using MemoryStream content = new(Content(bytes));
        Result<FileRegistration> registered = await Files.RegisterAsync(file, content);
        Assert.True(registered.IsSuccess, registered.Error?.ToString());
        Assert.True(registered.Value.IsNew);
        return registered.Value.File;
    }

    /// <summary>Runs the upload job for one file, as the scheduler would on the given attempt.</summary>
    public Task RunUploadAsync(long fileId, int attempt = 1, bool rename = false) =>
        UploadJob.RunAsync(new JobContext(fileId, FileUploadJob.Payload(fileId, rename), Guid.CreateVersion7(), attempt), CancellationToken.None);

    /// <summary>How many upload jobs the scheduler holds for this file.</summary>
    public async Task<int> ScheduledUploadsAsync(long fileId)
    {
        await using NpgsqlConnection connection = await Platform.OpenOwnerAsync();
        await using NpgsqlCommand command = new(
            "SELECT count(*) FROM core.scheduled_jobs WHERE kind = @kind AND status = 'scheduled' AND payload ->> 'fileId' = @file",
            connection);
        command.Parameters.AddWithValue("kind", Core.Jobs.JobKinds.FilesUpload);
        command.Parameters.AddWithValue("file", fileId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return (int)(long)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Sets <c>uploaded_at</c> back in time, the way a week going by would.</summary>
    public async Task AgeUploadAsync(long fileId, TimeSpan by)
    {
        await using NpgsqlConnection connection = await Platform.OpenOwnerAsync();
        await using NpgsqlCommand command = new("UPDATE core.files SET uploaded_at = uploaded_at - @by WHERE id = @id", connection);
        command.Parameters.AddWithValue("by", by);
        command.Parameters.AddWithValue("id", fileId);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Sets <c>created_at</c> back in time.</summary>
    public async Task AgeRowAsync(long fileId, TimeSpan by)
    {
        await using NpgsqlConnection connection = await Platform.OpenOwnerAsync();
        await using NpgsqlCommand command = new("UPDATE core.files SET created_at = created_at - @by WHERE id = @id", connection);
        command.Parameters.AddWithValue("by", by);
        command.Parameters.AddWithValue("id", fileId);
        await command.ExecuteNonQueryAsync();
    }

    public static byte[] Content(int bytes)
    {
        byte[] content = new byte[bytes];
        for (int index = 0; index < bytes; index++)
        {
            content[index] = (byte)(index % 251);
        }

        return content;
    }

    public async ValueTask DisposeAsync()
    {
        await Platform.DisposeAsync();
        try
        {
            Directory.Delete(DataDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A file still open on Windows; the temp folder is cleaned by the OS eventually.
        }
    }
}
