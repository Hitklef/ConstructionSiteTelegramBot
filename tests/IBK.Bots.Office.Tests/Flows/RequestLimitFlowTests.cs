using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Modules;
using IBK.Bots.Materials.Infrastructure.Flows;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Office.Tests.Flows;

/// <summary>
/// «💰 Ліміт заявки» (plan/15 §12, decided by the owner 2026-10-07): the estimator sets the limit of one request per
/// object from his menu — a sum, or «♾ Без ліміту» — and so may an administrator; the foreman cannot.
/// </summary>
public sealed class RequestLimitFlowTests
{
    private const string OperationCode = "materials.request_limit";

    [DatabaseFact]
    public async Task TheEstimatorSetsTheLimitOfOneRequestOnAnObjectAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(TheEstimatorSetsTheLimitOfOneRequestOnAnObjectAsync));

        // 💰 Ліміт заявки, started as its flow (an administrator's operation since 2026-10-13); one object, so the picker
        // fills itself in and the screen says there is none yet.
        await bot.StartOperationAsync("materials.request_limit");
        Assert.Contains(bot.Text("materials.limit.what", bot.Site.Name, bot.Text("materials.limit.none")), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.limit.none.btn"), bot.Buttons);

        // What is no sum is refused where it was typed, and so are nothing and too much.
        string hint = bot.Text("materials.limit.hint", Formats.Money(10_000_000_000, "uk"));
        foreach (string wrong in new[] { "багато", "0", "-5", "100 000 001" })
        {
            await bot.SendAsync(wrong);
            Assert.Contains(hint, bot.Last, StringComparison.Ordinal);
        }

        Assert.Equal(0, bot.Materials.Limit(bot.Site.Id));

        await bot.SendAsync("50 000 грн");
        Assert.Contains(bot.Messages, message => message.Contains(bot.Text("materials.limit.done", bot.Site.Name, Formats.Money(5_000_000, "uk")), StringComparison.Ordinal));
        Assert.Equal(5_000_000, bot.Materials.Limit(bot.Site.Id));
        Assert.Equal(1, await bot.CountAsync($"SELECT count(*) FROM core.audit_log WHERE action = 'settings.override.set' AND entity_id = '{RequestService.LimitSetting}' AND actor_user_id = {bot.Office.Id}"));

        // The next time the screen says what it is; «♾ Без ліміту» frees the object.
        await bot.StartOperationAsync("materials.request_limit");
        Assert.Contains(bot.Text("materials.limit.what", bot.Site.Name, Formats.Money(5_000_000, "uk")), bot.Last, StringComparison.Ordinal);
        await bot.SendAsync(bot.Text("materials.limit.none.btn"));
        Assert.Contains(bot.Messages, message => message.Contains(bot.Text("materials.limit.done", bot.Site.Name, bot.Text("materials.limit.none")), StringComparison.Ordinal));
        Assert.Equal(0, bot.Materials.Limit(bot.Site.Id));

        // A global limit set later reaches the objects without a limit of their own — not the one freed on purpose.
        ObjectInfo other = (await bot.Platform.Objects.CreateAsync(new NewObject("BER", "Береза"), actorUserId: null)).Value;
        Assert.True((await bot.Platform.SettingsAdministration.SetGlobalAsync(RequestService.LimitSetting, "100000", actorUserId: null)).IsSuccess);
        await bot.ReloadAsync();
        Assert.Equal(1_000_00, bot.Materials.Limit(other.Id));
        Assert.Equal(0, bot.Materials.Limit(bot.Site.Id));
    }

    [DatabaseFact]
    public async Task TheLimitIsTheEstimatorsAndTheAdministratorsNotTheForemansAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(TheLimitIsTheEstimatorsAndTheAdministratorsNotTheForemansAsync));
        UserInfo admin = (await bot.Platform.Users.CreateAsync(new NewUser("Адмін", "+380661234567", RoleCodes.Admin, [], TelegramUserId: 900), actorUserId: null)).Value;
        await bot.ReloadAsync();
        ModuleOperationsRegistry operations = bot.Platform.Services.GetRequiredService<ModuleOperationsRegistry>();

        // Since 2026-10-13 the limit is the administrator's to set: the estimator's menu is four buttons (plan/17 §10).
        Assert.DoesNotContain(operations.For(bot.Office), static operation => operation.Code == OperationCode);
        Assert.Contains(operations.For(admin), static operation => operation.Code == OperationCode);
        Assert.DoesNotContain(operations.For(bot.Foreman), static operation => operation.Code == OperationCode);

        // The foreman's menu has no such button, and typing its caption sets nothing.
        await bot.SendAsAsync("/start", OfficeHarness.ForemanAccount);
        Assert.DoesNotContain(bot.Text("materials.op.request_limit"), ForemanButtons(bot));
        await bot.SendAsAsync(bot.Text("materials.op.request_limit"), OfficeHarness.ForemanAccount);
        await bot.SendAsAsync("1", OfficeHarness.ForemanAccount);
        Assert.Equal(0, bot.Materials.Limit(bot.Site.Id));
    }

    private static IReadOnlyList<string> ForemanButtons(OfficeHarness bot) =>
        [.. bot.Telegram.Sent.LastOrDefault(static sent => sent.ChatId == OfficeHarness.ForemanAccount && sent.Message.ReplyKeyboard is not null)?.Message.ReplyKeyboard!.Rows.SelectMany(static row => row) ?? []];
}
