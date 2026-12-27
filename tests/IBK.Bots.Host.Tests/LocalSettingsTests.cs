using Microsoft.AspNetCore.Builder;

namespace IBK.Bots.Host.Tests;

/// <summary>
/// <c>appsettings.{Environment}.Local.json</c> (secrets, git-ignored) is read after the committed files and before
/// environment variables (README "Configuration"). The file is written next to the test binaries for a dedicated
/// environment name so that no other test sees it.
/// </summary>
public sealed class LocalSettingsTests
{
    private const string EnvironmentName = "LocalSettingsTest";

    [Fact]
    public async Task LocalFileOverridesCommittedFilesAndLosesToEnvironmentVariablesAsync()
    {
        string path = Path.Combine(AppContext.BaseDirectory, $"appsettings.{EnvironmentName}.Local.json");
        await File.WriteAllTextAsync(path, """{ "Local": { "OnlyInFile": "file", "Probe": "file" }, "Storage": { "DataDirectory": "from-local-file" } }""");
        Environment.SetEnvironmentVariable("Local__Probe", "environment");
        try
        {
            await using WebApplication app = HostApplication.Build(new HostApplicationOptions(["--environment", EnvironmentName, "--urls", "http://127.0.0.1:0"]));

            Assert.Equal("file", app.Configuration["Local:OnlyInFile"]);
            Assert.Equal("from-local-file", app.Configuration["Storage:DataDirectory"]); // appsettings.json says "data"
            Assert.Equal("environment", app.Configuration["Local:Probe"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable("Local__Probe", null);
            File.Delete(path);
        }
    }
}
