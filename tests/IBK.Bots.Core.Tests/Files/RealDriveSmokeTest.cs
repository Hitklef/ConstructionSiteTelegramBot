using System.Globalization;
using System.Text;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Files;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit.Abstractions;

namespace IBK.Bots.Core.Tests.Files;

/// <summary>
/// Plan/12 §9 (4): one real round trip to the owner's Drive — a folder found or made, a small file put in it, the
/// file renamed — run only where the two secrets are set and never in the ordinary suite, because it needs a key
/// and leaves a file behind. When the variables are absent the test prints why it did not run and asserts nothing.
/// <code>
/// IBK_DRIVE_CREDENTIALS=&lt;path to the service-account JSON&gt; IBK_DRIVE_ROOT=&lt;root folder id&gt; \
///   dotnet test tests/IBK.Bots.Core.Tests --filter RealDriveSmokeTest
/// </code>
/// Expect a folder <c>_smoke</c> under the root with one file <c>&lt;date&gt;_smoke-renamed_p1.txt</c>; delete it by hand.
/// </summary>
public sealed class RealDriveSmokeTest(ITestOutputHelper output)
{
    [Fact]
    public async Task TheRealDriveTakesAFolderAFileAndARenameAsync()
    {
        string? credentials = Environment.GetEnvironmentVariable("IBK_DRIVE_CREDENTIALS");
        string? root = Environment.GetEnvironmentVariable("IBK_DRIVE_ROOT");
        if (string.IsNullOrWhiteSpace(credentials) || string.IsNullOrWhiteSpace(root))
        {
            output.WriteLine("[skipped] IBK_DRIVE_CREDENTIALS / IBK_DRIVE_ROOT are not set; the live Drive call did not run.");
            return;
        }

        using DriveClient drive = new(Options.Create(new DriveOptions { CredentialsPath = credentials, RootFolderId = root }), NullLogger<DriveClient>.Instance);

        Result<string?> found = await drive.FindFolderAsync(root, "_smoke", CancellationToken.None);
        Assert.True(found.IsSuccess, found.Error?.ToString());
        string folder = found.Value ?? (await drive.CreateFolderAsync(root, "_smoke", CancellationToken.None)).Value;
        output.WriteLine($"[report] folder _smoke = {folder} ({(found.Value is null ? "created" : "found")})");

        string date = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        using MemoryStream content = new(Encoding.UTF8.GetBytes($"IBK.Bots smoke {DateTimeOffset.UtcNow:O}\n"));
        Result<DriveUploadResult> uploaded = await drive.UploadAsync(new DriveUploadRequest(content, content.Length, $"{date}_smoke_p1.txt", "text/plain", folder), CancellationToken.None);
        Assert.True(uploaded.IsSuccess, uploaded.Error?.ToString());
        output.WriteLine($"[report] uploaded {uploaded.Value.FileId} → {uploaded.Value.Url}");

        Result renamed = await drive.RenameAsync(uploaded.Value.FileId, $"{date}_smoke-renamed_p1.txt", CancellationToken.None);
        Assert.True(renamed.IsSuccess, renamed.Error?.ToString());
        output.WriteLine("[report] renamed; open the link above and check the name and the folder");
    }
}
