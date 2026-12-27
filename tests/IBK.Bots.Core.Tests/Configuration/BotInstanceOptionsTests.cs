using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace IBK.Bots.Core.Tests.Configuration;

/// <summary>plan/03 §7: <c>Bots:Defaults</c> overlaid by <c>Bots:Instances:&lt;name&gt;</c>, as named options and through <see cref="IBotInstanceCatalog"/>.</summary>
public sealed class BotInstanceOptionsTests
{
    private static readonly IReadOnlyDictionary<string, string?> Settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
    {
        ["Bots:Defaults:Enabled"] = "true",
        ["Bots:Defaults:Polling:TimeoutSeconds"] = "30",
        ["Bots:Defaults:Polling:Limit"] = "100",
        ["Bots:Defaults:Polling:RetryDelaySeconds"] = "7",
        ["Bots:Defaults:Modules:0"] = "expenses",
        ["Bots:Defaults:Modules:1"] = "staffing",
        ["Bots:Instances:main:Token"] = "1000000000:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
        ["Bots:Instances:main:MonitoringChatId"] = "-1001000000000",
        ["Bots:Instances:main:Polling:TimeoutSeconds"] = "15",
        ["Bots:Instances:office-only:Token"] = "1000000001:BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB",
        ["Bots:Instances:office-only:MonitoringChatId"] = "-1001000000001",
        ["Bots:Instances:office-only:Modules:0"] = "office",
    };

    [Fact]
    public void InstanceOverridesOneKeyAndInheritsTheRest()
    {
        BotInstanceOptions main = BotInstances.Resolve(Build(Settings), "main");

        Assert.Equal(15, main.Polling.TimeoutSeconds); // instance wins
        Assert.Equal(100, main.Polling.Limit); // inherited from Defaults
        Assert.Equal(7, main.Polling.RetryDelaySeconds);
        Assert.True(main.Enabled);
        Assert.Equal(["expenses", "staffing"], main.Modules); // inherited list, not duplicated
        Assert.Equal(-1001000000000, main.MonitoringChatId);
    }

    [Fact]
    public void InstanceModulesReplaceTheDefaultList()
    {
        BotInstanceOptions office = BotInstances.Resolve(Build(Settings), "office-only");

        Assert.Equal(["office"], office.Modules);
        Assert.Equal(30, office.Polling.TimeoutSeconds);
    }

    [Fact]
    public void NamedOptionsAndTheCatalogResolveTheSameValues()
    {
        IConfiguration configuration = Build(Settings);
        ServiceCollection services = new();
        services.AddPlatformOptions(configuration);
        using ServiceProvider provider = services.BuildServiceProvider();

        IBotInstanceCatalog catalog = provider.GetRequiredService<IBotInstanceCatalog>();
        Assert.Equal(["main", "office-only"], catalog.Names);
        Assert.Equal(15, catalog.Resolve("main").Polling.TimeoutSeconds);
        Assert.Equal(15, provider.GetRequiredService<IOptionsMonitor<BotInstanceOptions>>().Get("main").Polling.TimeoutSeconds);
        Assert.Equal(["office"], catalog.Resolve("office-only").Modules);
        Assert.Throws<KeyNotFoundException>(() => catalog.Resolve("unknown"));
    }

    [Fact]
    public void EnabledInstanceWithoutSecretsFailsNamingEachKeyAndWhereToSetIt()
    {
        Dictionary<string, string?> settings = new(Settings, StringComparer.OrdinalIgnoreCase)
        {
            ["Bots:Instances:main:Token"] = "",
            ["Bots:Instances:main:MonitoringChatId"] = "0",
        };
        ServiceCollection services = new();
        services.AddPlatformOptions(Build(settings));
        using ServiceProvider provider = services.BuildServiceProvider();

        OptionsValidationException failure = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptionsMonitor<BotInstanceOptions>>().Get("main"));

        Assert.Contains(failure.Failures, f => f.StartsWith("Bots:Instances:main:Token is empty — put the BotFather token", StringComparison.Ordinal) && f.Contains("Bots__Instances__main__Token", StringComparison.Ordinal));
        Assert.Contains(failure.Failures, f => f.StartsWith("Bots:Instances:main:MonitoringChatId is empty", StringComparison.Ordinal));
        Assert.DoesNotContain(failure.Failures, f => f.Contains("office-only", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Bots:Instances:main:Token", "not a token", "Bots:Instances:main:Token is invalid")]
    [InlineData("Bots:Instances:main:Modules:0", "Expenses", "module code \"Expenses\"")]
    [InlineData("Bots:Instances:main:Modules:0", "expense", "module code \"expense\" is not a module of this build")]
    [InlineData("Bots:Instances:main:Modules:0", "core", "module code \"core\" is not a module of this build")]
    [InlineData("Bots:Instances:main:Polling:TimeoutSeconds", "0", "Polling:TimeoutSeconds is invalid")]
    [InlineData("Bots:Instances:main:Polling:Limit", "101", "Polling:Limit is invalid")]
    public void InvalidValuesAreReportedWithTheKey(string key, string value, string expected)
    {
        Dictionary<string, string?> settings = new(Settings, StringComparer.OrdinalIgnoreCase) { [key] = value };
        ServiceCollection services = new();
        services.AddPlatformOptions(Build(settings));
        using ServiceProvider provider = services.BuildServiceProvider();

        OptionsValidationException failure = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptionsMonitor<BotInstanceOptions>>().Get("main"));

        Assert.Contains(failure.Failures, f => f.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void DisabledInstanceIsNotValidated()
    {
        Dictionary<string, string?> settings = new(Settings, StringComparer.OrdinalIgnoreCase)
        {
            ["Bots:Instances:main:Enabled"] = "false",
            ["Bots:Instances:main:Token"] = "",
        };
        ServiceCollection services = new();
        services.AddPlatformOptions(Build(settings));
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.False(provider.GetRequiredService<IBotInstanceCatalog>().Resolve("main").Enabled);
    }

    private static IConfiguration Build(IReadOnlyDictionary<string, string?> settings) =>
        new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
}
