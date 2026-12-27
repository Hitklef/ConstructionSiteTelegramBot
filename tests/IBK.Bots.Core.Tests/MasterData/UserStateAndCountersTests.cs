using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Core.Tests.MasterData;

/// <summary>
/// The two small per-person stores of plan/05: "where this foreman left off" (offered as the first button, UI_KIT) and
/// the service-wide counters that hand out public numbers (<c>D-00012</c>, part 16).
/// </summary>
public sealed class UserStateAndCountersTests
{
    [DatabaseFact]
    public async Task TheLastObjectIsRememberedPerModuleAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(TheLastObjectIsRememberedPerModuleAsync));
        IUserModuleState state = harness.Services.GetRequiredService<IUserModuleState>();
        (long userId, long soniashnyk, long voloshka) = await SeedAsync(harness);

        Assert.Null(await state.GetLastObjectAsync(userId, ModuleCodes.Expenses));

        await state.SetLastObjectAsync(userId, ModuleCodes.Expenses, soniashnyk);
        await state.SetLastObjectAsync(userId, ModuleCodes.Staffing, voloshka);

        Assert.Equal(soniashnyk, await state.GetLastObjectAsync(userId, ModuleCodes.Expenses));
        Assert.Equal(voloshka, await state.GetLastObjectAsync(userId, ModuleCodes.Staffing));

        // Writing again replaces the value instead of adding a row.
        await state.SetLastObjectAsync(userId, ModuleCodes.Expenses, voloshka);
        Assert.Equal(voloshka, await state.GetLastObjectAsync(userId, ModuleCodes.Expenses));
    }

    [DatabaseFact]
    public async Task ThePerModuleStateIsStoredAndClearedAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(ThePerModuleStateIsStoredAndClearedAsync));
        IUserModuleState state = harness.Services.GetRequiredService<IUserModuleState>();
        (long userId, long soniashnyk, _) = await SeedAsync(harness);

        await state.SetLastObjectAsync(userId, ModuleCodes.Core, soniashnyk);
        // Stored as jsonb, so PostgreSQL gives it back in its own spelling; the value is what matters.
        await state.SetStateAsync(userId, ModuleCodes.Core, """{"report":"expenses"}""");
        Assert.Equal("""{"report": "expenses"}""", await state.GetStateAsync(userId, ModuleCodes.Core));

        await state.SetStateAsync(userId, ModuleCodes.Core, null);
        Assert.Null(await state.GetStateAsync(userId, ModuleCodes.Core));

        // Clearing the state is not forgetting the object.
        Assert.Equal(soniashnyk, await state.GetLastObjectAsync(userId, ModuleCodes.Core));
    }

    /// <summary>Two processes must never hand out the same public number, so the counter is consumed in one statement.</summary>
    [DatabaseFact]
    public async Task CountersHandOutEveryNumberOnceAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(CountersHandOutEveryNumberOnceAsync));
        ICounters counters = harness.Services.GetRequiredService<ICounters>();

        Assert.Equal(0, await counters.PeekAsync("deliveries_seq"));

        long[] numbers = await Task.WhenAll(Enumerable.Range(0, 25).Select(async _ => await counters.NextAsync("deliveries_seq")));

        Assert.Equal(Enumerable.Range(1, 25).Select(static value => (long)value), numbers.Order());
        Assert.Equal(25, await counters.PeekAsync("deliveries_seq"));
    }

    [DatabaseFact]
    public async Task CountersAreIndependentOfEachOtherAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(CountersAreIndependentOfEachOtherAsync));
        ICounters counters = harness.Services.GetRequiredService<ICounters>();

        Assert.Equal(1, await counters.NextAsync("deliveries_seq"));
        Assert.Equal(1, await counters.NextAsync("something_else_seq"));
        Assert.Equal(2, await counters.NextAsync("deliveries_seq"));
    }

    private static async Task<(long UserId, long First, long Second)> SeedAsync(MasterDataHarness harness)
    {
        UserInfo person = (await harness.Users.CreateAsync(new NewUser("Петро Прораб", "0501234567", RoleCodes.Foreman), actorUserId: null)).Value;
        ObjectInfo soniashnyk = (await harness.Objects.CreateAsync(new NewObject("SON", "Соняшник"), actorUserId: null)).Value;
        ObjectInfo voloshka = (await harness.Objects.CreateAsync(new NewObject("VOL", "Волошка"), actorUserId: null)).Value;
        return (person.Id, soniashnyk.Id, voloshka.Id);
    }
}
