using IBK.Bots.Core.Configuration;
using Microsoft.Extensions.Configuration;

namespace IBK.Bots.Core.Tests.Configuration;

/// <summary>SECURITY: the report shows every platform value except secrets, which appear as *** or (empty); the environment never appears.</summary>
public sealed class ConfigurationReportTests
{
    [Fact]
    public void SecretsAreMaskedAndTheEnvironmentIsNotListed()
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Storage:DataDirectory"] = "/data",
            ["Bots:Instances:main:Token"] = "1000000000:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
            ["Bots:Instances:main:MonitoringChatId"] = "-100",
            ["Database:App"] = "Host=db;Password=secret",
            ["Backup:Key"] = "",
            ["Modules:Expenses:GoogleSheets:ServiceAccountPrivateKey"] = "-----BEGIN PRIVATE KEY-----",
            ["Ai:Vision:Languages"] = "ukr+rus+eng",
            ["PATH"] = "/usr/bin",
        }).Build();

        IReadOnlyList<string> lines = ConfigurationReport.Render(configuration, ["Modules:Expenses:GoogleSheets:ServiceAccountClientEmail"]);

        Assert.Contains("Storage:DataDirectory = /data", lines);
        Assert.Contains("Bots:Instances:main:Token = ***", lines);
        Assert.Contains("Bots:Instances:main:MonitoringChatId = -100", lines);
        Assert.Contains("Database:App = ***", lines);
        Assert.Contains("Backup:Key = (empty)", lines);
        Assert.Contains("Modules:Expenses:GoogleSheets:ServiceAccountPrivateKey = ***", lines); // by name heuristic
        Assert.Contains("Ai:Vision:Languages = ukr+rus+eng", lines);
        Assert.DoesNotContain(lines, line => line.Contains("secret", StringComparison.Ordinal) || line.Contains("AAAA", StringComparison.Ordinal) || line.StartsWith("PATH", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Bots:Instances:anything:Token", true)]
    [InlineData("Database:ReportsReadOnly", true)]
    [InlineData("Seed:FirstAdmin:Phone", true)]
    [InlineData("Ai:OAuthToken", true)]
    [InlineData("Some:Module:Password", true)]
    [InlineData("Bots:Instances:main:MonitoringChatId", false)]
    [InlineData("Ai:Model", false)]
    public void SecretDetectionCoversAttributesAndNames(string key, bool secret) =>
        Assert.Equal(secret, ConfigurationSecrets.IsSecret(key));
}
