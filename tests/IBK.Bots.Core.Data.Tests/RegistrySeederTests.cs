using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Data.Entities;
using IBK.Bots.Core.Data.Seeding;
using IBK.Bots.Testing.Database;
using Microsoft.EntityFrameworkCore;

namespace IBK.Bots.Core.Data.Tests;

/// <summary>DB_SCHEMA §7: the registry follows the code and the configuration on every start, and never deletes a bot.</summary>
public sealed class RegistrySeederTests
{
    [Theory]
    [InlineData("1000000000:AAA", 1000000000L)]
    [InlineData("  7777777:token  ", 7777777L)]
    [InlineData("", null)]
    [InlineData("no-colon", null)]
    [InlineData(":AAA", null)]
    [InlineData("abc:AAA", null)]
    public void TheTelegramBotIdIsTheTokenPrefix(string token, long? expected) =>
        Assert.Equal(expected, RegistrySeeder.TelegramBotId(token));

    [DatabaseFact]
    public async Task EveryModuleOfTheCodeIsRegisteredAsync()
    {
        await using DatabaseHarness harness = await DatabaseHarness.CreateAsync(nameof(EveryModuleOfTheCodeIsRegisteredAsync));
        await harness.Migrator.RunAsync(CancellationToken.None);

        await using CoreDbContext context = harness.CreateOwnerContext();
        List<RegisteredModule> modules = await context.Modules.OrderBy(module => module.Code).ToListAsync(CancellationToken.None);

        Assert.Equal(ModuleCodes.All.Order(StringComparer.Ordinal), modules.Select(module => module.Code));
        Assert.All(modules, module => Assert.Equal(ModuleCodes.NameKey(module.Code), module.NameKey));
        Assert.True(Assert.Single(modules, module => module.Code == ModuleCodes.Core).IsHidden);
        Assert.All(modules, module => Assert.True(module.IsEnabled));
    }

    [DatabaseFact]
    public async Task TheModuleListOfABotFollowsConfigurationAsync()
    {
        await using DatabaseHarness harness = await DatabaseHarness.CreateAsync(
            nameof(TheModuleListOfABotFollowsConfigurationAsync),
            FakeBotInstanceCatalog.With("main", ModuleCodes.Expenses, ModuleCodes.Staffing));
        await harness.Migrator.RunAsync(CancellationToken.None);

        await using (CoreDbContext first = harness.CreateOwnerContext())
        {
            Bot bot = await first.Bots.Include(bot => bot.Modules).SingleAsync(CancellationToken.None);
            Assert.Equal([ModuleCodes.Expenses, ModuleCodes.Staffing], bot.Modules.OrderBy(link => link.SortOrder).Select(link => link.ModuleCode));
        }

        // The owner removes a module from the bot and adds another one: the link rows follow, the bot row stays.
        await using DatabaseHarness reconfigured = await DatabaseHarness.CreateAsync(
            nameof(TheModuleListOfABotFollowsConfigurationAsync) + "_2",
            FakeBotInstanceCatalog.With("main", ModuleCodes.Materials));
        await reconfigured.Migrator.RunAsync(CancellationToken.None);

        await using CoreDbContext second = reconfigured.CreateOwnerContext();
        Bot updated = await second.Bots.Include(bot => bot.Modules).SingleAsync(CancellationToken.None);
        Assert.Equal(ModuleCodes.Materials, Assert.Single(updated.Modules).ModuleCode);
    }

    [DatabaseFact]
    public async Task ABotThatLeavesConfigurationIsDisabledNotDeletedAsync()
    {
        await using DatabaseHarness harness = await DatabaseHarness.CreateAsync(
            nameof(ABotThatLeavesConfigurationIsDisabledNotDeletedAsync),
            FakeBotInstanceCatalog.With("main", ModuleCodes.Expenses));
        await harness.Migrator.RunAsync(CancellationToken.None);

        // A second seeding run with an empty catalog stands for "the bot was removed from configuration".
        RegistrySeeder seeder = new(FakeBotInstanceCatalog.Empty);
        await using (CoreDbContext context = harness.CreateOwnerContext())
        {
            await seeder.SeedAsync(new SingleContextSession(context), CancellationToken.None);
        }

        await using CoreDbContext reread = harness.CreateOwnerContext();
        Bot bot = await reread.Bots.SingleAsync(CancellationToken.None);
        Assert.False(bot.IsEnabled);
    }

    [DatabaseFact]
    public async Task SeedingTwiceChangesNothingAsync()
    {
        await using DatabaseHarness harness = await DatabaseHarness.CreateAsync(
            nameof(SeedingTwiceChangesNothingAsync),
            FakeBotInstanceCatalog.With("main", ModuleCodes.Expenses));
        await harness.Migrator.RunAsync(CancellationToken.None);
        await harness.Migrator.RunAsync(CancellationToken.None);

        await using CoreDbContext context = harness.CreateOwnerContext();
        Assert.Equal(ModuleCodes.All.Count, await context.Modules.CountAsync(CancellationToken.None));
        Assert.Equal(1, await context.Bots.CountAsync(CancellationToken.None));
        Assert.Equal(1, await context.BotModules.CountAsync(CancellationToken.None));
    }

    /// <summary>A seeding session over one already-built context (the migrator builds its own).</summary>
    private sealed class SingleContextSession(CoreDbContext context) : ISeedingSession
    {
        public TContext Context<TContext>()
            where TContext : DbContext => context as TContext ?? throw new InvalidOperationException($"{typeof(TContext).Name} is not available in this session.");
    }
}
