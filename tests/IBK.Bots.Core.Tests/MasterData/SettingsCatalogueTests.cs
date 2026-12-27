using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.MasterData;

namespace IBK.Bots.Core.Tests.MasterData;

/// <summary>
/// The settings catalogue is the contract between the code and the admin panel (plan/05 §4): every part appends keys to
/// it, so the rules that keep it usable are checked here rather than discovered in production.
/// </summary>
public sealed class SettingsCatalogueTests
{
    [Fact]
    public void EveryKeyAppearsOnce()
    {
        string[] duplicates = [.. SettingsCatalogue.All
            .GroupBy(static definition => definition.Key, StringComparer.Ordinal)
            .Where(static group => group.Count() > 1)
            .Select(static group => group.Key)];

        Assert.Empty(duplicates);
    }

    [Fact]
    public void EveryKeyIsDottedLowerCase()
    {
        string[] wrong = [.. SettingsCatalogue.All
            .Select(static definition => definition.Key)
            .Where(static key => key.Any(char.IsUpper) || !key.Contains('.', StringComparison.Ordinal) || key.StartsWith('.') || key.EndsWith('.'))];

        Assert.Empty(wrong);
    }

    [Fact]
    public void EveryValueTypeIsOneTheResolverKnows()
    {
        string[] unknown = [.. SettingsCatalogue.All
            .Where(static definition => !SettingValueTypes.All.Contains(definition.ValueType, StringComparer.Ordinal))
            .Select(static definition => $"{definition.Key}: {definition.ValueType}")];

        Assert.Empty(unknown);
    }

    /// <summary>
    /// A default that does not parse as its own type would hand the hot path a zero on the first start, and the
    /// administration service would refuse the very value the seeder wrote.
    /// </summary>
    [Fact]
    public void EveryDefaultIsAValidValueOfItsOwnType()
    {
        string[] broken = [.. SettingsCatalogue.All
            .Where(static definition => definition.DefaultValue is not null && !SettingValueTypes.IsValid(definition.ValueType, definition.DefaultValue))
            .Select(static definition => $"{definition.Key} = \"{definition.DefaultValue}\" is not a {definition.ValueType}")];

        Assert.Empty(broken);
    }

    /// <summary>A key that names a module must name one the platform knows, or the admin panel cannot group it.</summary>
    [Fact]
    public void EveryModuleCodeIsKnown()
    {
        string[] unknown = [.. SettingsCatalogue.All
            .Where(static definition => definition.ModuleCode is not null && !ModuleCodes.All.Contains(definition.ModuleCode, StringComparer.Ordinal))
            .Select(static definition => $"{definition.Key}: {definition.ModuleCode}")];

        Assert.Empty(unknown);
    }

    /// <summary>plan/05 §4 lists the keys the first release must carry; a lost one is a policy nobody can change any more.</summary>
    [Theory]
    [InlineData("draft.idle_minutes")]
    [InlineData("confirm.staffing")]
    [InlineData("access.module.expenses")]
    [InlineData("expenses.auto_write_confidence")]
    [InlineData("module.max_handlers")]
    [InlineData("flood.updates_per_10s")]
    [InlineData("notify.progress_after_seconds")]
    [InlineData("approvals.stale_hours")]
    [InlineData("files.buffer_keep_days")]
    [InlineData("log.retention_days")]
    [InlineData(SettingsCatalogue.MonitoringChatId)]
    [InlineData("ai.budget_usd.global")]
    public void ThePlannedKeysAreInTheCatalogue(string key) =>
        Assert.NotNull(SettingsCatalogue.All.FirstOrDefault(definition => definition.Key == key));

    /// <summary>The default snapshot is what a process resolves with before its first load: it must already answer.</summary>
    [Fact]
    public void TheDefaultSnapshotAnswersEveryKeyOfTheCatalogue()
    {
        foreach (SettingDefinition definition in SettingsCatalogue.All)
        {
            Assert.NotNull(SettingsSnapshot.Defaults.Describe(definition.Key));
            Assert.Equal(definition.DefaultValue, SettingsSnapshot.Defaults.Resolve(definition.Key, null, null));
        }
    }
}
