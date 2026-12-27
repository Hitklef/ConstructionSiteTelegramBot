using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Notifications;
using IBK.Bots.Core.Modules;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IBK.Bots.Testing;

/// <summary>
/// The notification contract every module must pass (NOTIFICATIONS §2–§3, plan/23 §4): the module answers "what did I
/// send today?" through an <see cref="IProcessingStatusProvider"/> that speaks the platform's nine states, every text
/// the platform will show for it exists in all three languages (its name, its menu caption, the texts of every event it
/// declares — with a "next step" for the ones a person is shown), and an acknowledgement and a result for one of its
/// subjects reach the person through the platform's notifier. A module part subclasses this with its module and, when
/// it has records, overrides <see cref="ArrangeAsync"/> so that the provider has something of the foreman's to list.
/// </summary>
/// <typeparam name="TModule">The module under test.</typeparam>
public abstract class NotificationContractTests<TModule>
    where TModule : IBotModule
{
    protected const long ForemanAccount = 100;

    protected abstract TModule CreateModule();

    /// <summary>What the composition root adds beside the platform and the module (see <c>SecurityContractTests</c>); nothing by default.</summary>
    protected virtual void ConfigurePlatform(IServiceCollection services)
    {
    }

    /// <summary>Puts something of the foreman's into the module, so that <c>TodayAsync</c> has an item to list; empty by default.</summary>
    /// <summary>
    /// Other modules registered beside the one under test. A module that is a **viewer** of other modules' records
    /// — the office of part 17, the admin of 18 — has nothing to show without them, and a contract run against an
    /// empty screen proves nothing. Empty for every module that owns what it shows.
    /// </summary>
    protected virtual IReadOnlyList<IBotModule> Companions => [];

    protected virtual Task ArrangeAsync(MasterDataHarness platform, UserInfo foreman, ObjectInfo site) => Task.CompletedTask;

    /// <summary>The subject type the module raises notifications for (<c>submission</c>, <c>delivery</c>…).</summary>
    protected virtual string SubjectType => "submission";

    [DatabaseFact]
    public async Task TheModuleAnswersWhatDidISendTodayInThePlatformsStatesAsync()
    {
        await using Fixture fixture = await StartAsync(nameof(TheModuleAnswersWhatDidISendTodayInThePlatformsStatesAsync));
        await ArrangeAsync(fixture.Platform, fixture.Foreman, fixture.Site);

        IReadOnlyList<IProcessingStatusProvider> providers =
            [.. fixture.Platform.Services.GetServices<IProcessingStatusProvider>().Where(candidate => candidate.ModuleCode == fixture.Module.Code)];

        // A module that owns no records of a person's own has nothing to answer with, and saying so is the honest
        // answer: the office of part 17 is a viewer of other modules' rows. What it may not be is a module that
        // keeps its own table and still cannot say what somebody handed in today.
        if (providers.Count == 0)
        {
            Assert.Null(fixture.Module.DbContextType);
            return;
        }

        IProcessingStatusProvider provider = Assert.Single(providers);

        foreach (string language in Languages.All)
        {
            IReadOnlyList<ProcessingItem> today = await provider.TodayAsync(fixture.Foreman.Id, DateOnly.FromDateTime(DateTime.UtcNow), language);
            Assert.All(today, item =>
            {
                Assert.Contains(item.State, ProcessingStates.All);
                Assert.False(string.IsNullOrWhiteSpace(item.Summary), "an item without a summary reads as nothing");
                Assert.False(string.IsNullOrWhiteSpace(item.SubjectType));
            });
        }
    }

    [DatabaseFact]
    public async Task EveryTextThePlatformShowsForTheModuleExistsInAllThreeLanguagesAsync()
    {
        await using Fixture fixture = await StartAsync(nameof(EveryTextThePlatformShowsForTheModuleExistsInAllThreeLanguagesAsync));
        ITexts texts = fixture.Platform.Texts;
        List<string> missing = [];

        foreach (string language in Languages.All)
        {
            Check(texts, ModuleCodes.NameKey(fixture.Module.Code), language, missing);
            Check(texts, fixture.Module.MenuEntry.CaptionKey, language, missing);
            foreach (EventDefinition definition in fixture.Module.Events)
            {
                Check(texts, definition.UserTextKey, language, missing);
                Check(texts, definition.MonitoringTextKey, language, missing);
                if (definition.IsUserFacing)
                {
                    Check(texts, definition.UserNextKey, language, missing);
                }
            }
        }

        Assert.Empty(missing);

        static void Check(ITexts texts, string key, string language, List<string> missing)
        {
            if (!texts.Has(key, language))
            {
                missing.Add($"{key} ({language})");
            }
        }
    }

    [DatabaseFact]
    public async Task AnAcknowledgementAndAResultReachThePersonAsync()
    {
        await using Fixture fixture = await StartAsync(nameof(AnAcknowledgementAndAResultReachThePersonAsync));
        NotifySubject subject = new(fixture.Module.Code, SubjectType, 1, fixture.Foreman.Id, fixture.Site.Id, "contract");

        int? card = await fixture.Platform.Notify.AcknowledgeAsync(subject, "main", ForemanAccount, "acknowledgement", [fixture.Site.Name]);

        // Sent now, not queued (NOTIFICATIONS §3.1), and it is a card the result can edit.
        Assert.NotNull(card);
        Assert.Single(fixture.Platform.Transport!.Sent, message => message.ChatId == ForemanAccount);

        await fixture.Platform.Notify.ResultAsync(subject, new FlowResult(ProcessingStates.Done, "contract result"), card);
        await fixture.Platform.Notify.ServiceNoticeAsync(fixture.Foreman.Id, "main", Dependencies.TextKey(Dependencies.Drive));

        // Both the result and the service notice are rows of the outbox for this person, keyed to the module.
        Assert.True(await fixture.QueuedAsync(fixture.Foreman.Id) >= 1, "the result was not queued for the person");
    }

    /// <summary>The platform with the module, a bot, one foreman on one object.</summary>
    protected async Task<Fixture> StartAsync(string purpose)
    {
        TModule module = CreateModule();
        MasterDataHarness platform = await MasterDataHarness.CreateAsync(purpose, clock: new ControllableClock(), bot: "main", modules: [module, .. Companions], services: ConfigurePlatform);
        ObjectInfo site = (await platform.Objects.CreateAsync(new NewObject("NTF", "Нотифний"), actorUserId: null)).Value;
        UserInfo foreman = (await platform.Users.CreateAsync(new NewUser("Петро Прораб", "+380501234567", RoleCodes.Foreman, [site.Id], TelegramUserId: ForemanAccount), actorUserId: null)).Value;
        await platform.ReloadAsync();
        return new Fixture(platform, module, foreman, site);
    }

    /// <summary>What <see cref="StartAsync"/> built: the platform, the module, the person and the object.</summary>
    protected sealed class Fixture(MasterDataHarness platform, TModule module, UserInfo foreman, ObjectInfo site) : IAsyncDisposable
    {
        public MasterDataHarness Platform { get; } = platform;

        public TModule Module { get; } = module;

        public UserInfo Foreman { get; } = foreman;

        public ObjectInfo Site { get; } = site;

        /// <summary>How many messages wait in the outbox for the person.</summary>
        public async Task<int> QueuedAsync(long userId)
        {
            await using Npgsql.NpgsqlConnection connection = await Platform.OpenOwnerAsync();
            await using Npgsql.NpgsqlCommand command = new("SELECT count(*) FROM core.notifications WHERE recipient_user_id = @user", connection);
            command.Parameters.AddWithValue("user", userId);
            return (int)(long)(await command.ExecuteScalarAsync())!;
        }

        public ValueTask DisposeAsync() => Platform.DisposeAsync();
    }
}
