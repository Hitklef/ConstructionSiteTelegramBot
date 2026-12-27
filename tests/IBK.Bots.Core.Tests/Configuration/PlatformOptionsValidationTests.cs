using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace IBK.Bots.Core.Tests.Configuration;

/// <summary>Every platform section validates on start with a message that names the key (plan/03 §4).</summary>
public sealed class PlatformOptionsValidationTests
{
    [Fact]
    public void DefaultsOfTheCommittedModelAreValid()
    {
        using ServiceProvider provider = Provider([]);

        Assert.Equal("data", provider.GetRequiredService<IOptions<StorageOptions>>().Value.DataDirectory);
        Assert.True(provider.GetRequiredService<IOptions<DatabaseOptions>>().Value.IsConfigured);
        Assert.Equal("02:30", provider.GetRequiredService<IOptions<BackupOptions>>().Value.Time);
        Assert.False(provider.GetRequiredService<IOptions<DriveOptions>>().Value.IsConfigured);
        Assert.False(provider.GetRequiredService<IOptions<SeedOptions>>().Value.FirstAdmin.IsConfigured);
    }

    [Theory]
    [InlineData("Storage:DataDirectory", "", "Storage:DataDirectory is empty")]
    [InlineData("Database:Migrations", "", "Database:Migrations is empty")]
    [InlineData("Database:App", "", "Database:App is empty")]
    [InlineData("Database:ReportsReadOnly", "", "Database:ReportsReadOnly is empty")]
    [InlineData("Backup:Time", "2:30pm", "Backup:Time is invalid")]
    [InlineData("Backup:Key", "not-base64", "Backup:Key is invalid")]
    [InlineData("Backup:KeepDays", "0", "Backup:KeepDays is invalid")]
    [InlineData("Ai:Model", "", "Ai:Model is empty")]
    [InlineData("Ai:TimeoutSeconds", "5", "Ai:TimeoutSeconds is invalid")]
    [InlineData("Ai:PermissionMode", "yolo", "Ai:PermissionMode is invalid")]
    [InlineData("Drive:RootFolderId", "folder", "Drive:CredentialsPath is empty")]
    [InlineData("Seed:FirstAdmin:Phone", "0501234567", "Seed:FirstAdmin:Phone is invalid")]
    public void InvalidValueFailsWithTheKeyAndTheNextStep(string key, string value, string expected)
    {
        using ServiceProvider provider = Provider(new Dictionary<string, string?> { [key] = value });

        OptionsValidationException failure = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IStartupValidator>().Validate());

        Assert.Contains(failure.Failures, f => f.Contains(expected, StringComparison.Ordinal));
        Assert.Contains(failure.Failures, f => f.Contains("appsettings", StringComparison.Ordinal) || f.Contains("__", StringComparison.Ordinal));
    }

    [Fact]
    public void CompleteValuesPass()
    {
        using ServiceProvider provider = Provider(new Dictionary<string, string?>
        {
            ["Backup:Key"] = Convert.ToBase64String(new byte[32]),
            ["Drive:RootFolderId"] = "folder",
            ["Drive:CredentialsPath"] = "/data/secrets/service-account.json",
            ["Seed:FirstAdmin:Phone"] = "+380501234567",
            ["Seed:FirstAdmin:TelegramUserId"] = "12345",
        });

        provider.GetRequiredService<IStartupValidator>().Validate();
        Assert.True(provider.GetRequiredService<IOptions<BackupOptions>>().Value.HasKey);
    }

    private static ServiceProvider Provider(IEnumerable<KeyValuePair<string, string?>> overrides)
    {
        Dictionary<string, string?> settings = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Storage:DataDirectory"] = "data",
            ["Bots:Instances:main:Enabled"] = "false",
            // Required from part 04: the platform does not run without its three database connections.
            ["Database:Migrations"] = "Host=db;Username=ibk_owner;Password=x",
            ["Database:App"] = "Host=db;Username=ibk_runtime;Password=x",
            ["Database:ReportsReadOnly"] = "Host=db;Username=ibk_reports_ro;Password=x",
        };
        foreach ((string key, string? value) in overrides)
        {
            settings[key] = value;
        }

        ServiceCollection services = new();
        services.AddPlatformOptions(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        return services.BuildServiceProvider();
    }
}
