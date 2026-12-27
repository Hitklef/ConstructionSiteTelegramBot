using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data.Entities;
using IBK.Bots.Core.Data.Startup;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Core.Incidents;
using IBK.Bots.Core.MasterData;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Core.Tests.MasterData;

/// <summary>
/// The first start of the runbook (deploy/runbook.md §1.2): the monitoring group's id is required to start and is
/// learned from the running bot, so the first start is made with <c>-1</c>. Part 21's review found that the platform
/// had no notion of that state — the placeholder was seeded into <c>monitoring.chat_id</c> for good (the seeder never
/// touches an existing value), so the real id put into <c>.env</c> afterwards would never have reached the group,
/// and the job that invites a new administrator would have asked Telegram for a link to chat −1, failed and retried.
/// </summary>
public sealed class MonitoringGroupBootstrapTests
{
    private const long RealGroup = -1001234567890;

    private const long AdminAccount = 4242;

    private static readonly DispatchTuning Fast = new() { NotificationPass = TimeSpan.FromMilliseconds(20) };

    [DatabaseFact]
    public async Task TheGroupIdFollowsTheConfigurationOnEveryStartAsync()
    {
        MutableBotCatalog bots = new(BotInstanceOptions.MonitoringChatIdNotYet);
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(TheGroupIdFollowsTheConfigurationOnEveryStartAsync),
            bot: "main",
            services: services => services.AddSingleton<IBotInstanceCatalog>(bots));
        DatabaseMigrator migrator = harness.Services.GetRequiredService<DatabaseMigrator>();

        // The placeholder is not a group: the setting stays empty, and nothing is addressed to chat −1.
        Assert.Null(harness.Settings.ResolveRaw(SettingsCatalogue.MonitoringChatId));
        Assert.Null(harness.Services.GetRequiredService<MonitoringGroupNotifier>().ChatId);

        // The owner learns the id, writes it into .env and restarts: the setting follows.
        bots.MonitoringChatId = RealGroup;
        await migrator.SeedAsync(CancellationToken.None);
        await harness.ReloadAsync();
        Assert.Equal(RealGroup, harness.Settings.Resolve<long?>(SettingsCatalogue.MonitoringChatId));
        Assert.Equal(RealGroup, harness.Services.GetRequiredService<MonitoringGroupNotifier>().ChatId);

        // The configuration wins over the screen while it names a real group — the id lives in .env.
        await harness.SettingsAdministration.SetGlobalAsync(SettingsCatalogue.MonitoringChatId, "-1009999", actorUserId: null);
        await migrator.SeedAsync(CancellationToken.None);
        await harness.ReloadAsync();
        Assert.Equal(RealGroup, harness.Settings.Resolve<long?>(SettingsCatalogue.MonitoringChatId));

        // And a value set on the screen survives when the configuration names no group at all.
        bots.MonitoringChatId = BotInstanceOptions.MonitoringChatIdNotYet;
        await harness.SettingsAdministration.SetGlobalAsync(SettingsCatalogue.MonitoringChatId, "-1009999", actorUserId: null);
        await migrator.SeedAsync(CancellationToken.None);
        await harness.ReloadAsync();
        Assert.Equal(-1009999, harness.Settings.Resolve<long?>(SettingsCatalogue.MonitoringChatId));

        // A placeholder that reached the table (an older build seeded it) is cleared rather than kept as a group.
        await harness.SettingsAdministration.SetGlobalAsync(SettingsCatalogue.MonitoringChatId, "-1", actorUserId: null);
        await migrator.SeedAsync(CancellationToken.None);
        await harness.ReloadAsync();
        Assert.Null(harness.Settings.ResolveRaw(SettingsCatalogue.MonitoringChatId));
        Assert.Null(harness.Services.GetRequiredService<MonitoringGroupNotifier>().ChatId);
    }

    /// <summary>
    /// plan/18 §4: a new administrator is sent a single-use link to the monitoring group. With the placeholder the
    /// job has nothing to send and says nothing; with a real group it asks Telegram for a link to that group and
    /// sends it to the person — the one path of part 18 that no test had driven, whose text was among the missing.
    /// </summary>
    [DatabaseFact]
    public async Task ANewAdministratorIsInvitedOnceTheGroupExistsAsync()
    {
        MutableBotCatalog bots = new(BotInstanceOptions.MonitoringChatIdNotYet);
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(ANewAdministratorIsInvitedOnceTheGroupExistsAsync),
            bot: "main",
            tuning: Fast,
            services: services => services.AddSingleton<IBotInstanceCatalog>(bots));

        UserInfo admin = (await harness.Users.CreateAsync(
            new NewUser("Оксана Адмін", "+380441234567", RoleCodes.Admin, TelegramUserId: AdminAccount), actorUserId: null)).Value;
        await harness.ReloadAsync();

        // Creating the administrator queued the invitation; without a group it does nothing and fails nothing.
        Assert.Equal(1, await harness.Scheduler.RunDueAsync(CancellationToken.None));
        Assert.Empty(harness.Transport!.InviteLinks);
        Assert.Empty(harness.Transport.Sent);
        Assert.Equal(0, await harness.JobStore.CountAsync(JobStatuses.Error, CancellationToken.None));
        Assert.Equal(1, await harness.JobStore.CountAsync(JobStatuses.Done, CancellationToken.None));

        // With the group known, the same job asks for a link to it and the person gets it, with the link in the text.
        bots.MonitoringChatId = RealGroup;
        await harness.Jobs.EnqueueAsync(UserAdministration.MonitoringInviteFor(admin.Id), CancellationToken.None);
        Assert.Equal(1, await harness.Scheduler.RunDueAsync(CancellationToken.None));

        (long chatId, DateTimeOffset? expires) = Assert.Single(harness.Transport.InviteLinks);
        Assert.Equal(RealGroup, chatId);
        Assert.NotNull(expires);
        SentMessage sent = Assert.Single(harness.Transport.Sent);
        Assert.Equal(AdminAccount, sent.ChatId);
        Assert.Contains("https://t.me/+fake1", sent.Message.Text, StringComparison.Ordinal);
        Assert.Contains(harness.Texts.Resolve("monitoring.invite", Languages.Default, "https://t.me/+fake1"), sent.Message.Text, StringComparison.Ordinal);
    }

    /// <summary>
    /// plan/18 §4, the main path: an administrator created before they ever started the bot gets the link "as the
    /// first message after the binding". The job runs at creation and finds nobody to send to; the binding asks
    /// for it again — which, until part 21's review, the dedupe key folded into the row that had already run.
    /// </summary>
    [DatabaseFact]
    public async Task AnAdministratorWhoStartsTheBotLaterIsInvitedOnBindingAsync()
    {
        MutableBotCatalog bots = new(RealGroup);
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(
            nameof(AnAdministratorWhoStartsTheBotLaterIsInvitedOnBindingAsync),
            bot: "main",
            tuning: Fast,
            services: services => services.AddSingleton<IBotInstanceCatalog>(bots));

        await harness.Users.CreateAsync(new NewUser("Оксана Адмін", "+380441234567", RoleCodes.Admin), actorUserId: null);
        await harness.ReloadAsync();

        // Nobody to send to yet: the job runs, does nothing and fails nothing.
        Assert.Equal(1, await harness.Scheduler.RunDueAsync(CancellationToken.None));
        Assert.Empty(harness.Transport!.InviteLinks);

        // The person shares their number; onboarding binds them and asks for the invitation again.
        await harness.Engine.HandleAsync(TestUpdates.Contact("+380441234567", owner: AdminAccount, chatId: AdminAccount, telegramUserId: AdminAccount, bot: "main"), CancellationToken.None);
        Assert.Equal(1, await harness.Scheduler.RunDueAsync(CancellationToken.None));

        Assert.Equal(RealGroup, Assert.Single(harness.Transport.InviteLinks).ChatId);
        Assert.Contains(
            harness.Transport.Sent,
            sent => sent.ChatId == AdminAccount && sent.Message.Text.Contains("https://t.me/+fake1", StringComparison.Ordinal));
    }

    /// <summary>A catalogue whose one bot the test can reconfigure between two seedings, as a restart with a new .env would.</summary>
    private sealed class MutableBotCatalog(long monitoringChatId) : IBotInstanceCatalog
    {
        public long MonitoringChatId { get; set; } = monitoringChatId;

        public IReadOnlyList<string> Names => ["main"];

        public BotInstanceOptions Resolve(string name) =>
            name == "main"
                ? new BotInstanceOptions { Enabled = true, Token = "0:test", Modules = [], MonitoringChatId = MonitoringChatId }
                : throw new KeyNotFoundException(name);
    }
}
