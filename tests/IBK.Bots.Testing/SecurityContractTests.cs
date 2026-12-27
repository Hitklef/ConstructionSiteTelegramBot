using System.Globalization;
using System.Net;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Modules;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace IBK.Bots.Testing;

/// <summary>
/// The security contract every module must pass (SECURITY §3, §4, §8; plan/24 §4): a stranger gets onboarding and
/// nothing else, an inactive person gets "contact the administrator" and nothing else, a forged button press changes
/// nothing, oversize inputs are refused before any work, and a flood from one person neither reaches the module nor
/// delays anybody else. A module part subclasses this with its module and — where it has records a forged payload
/// could point at — overrides <see cref="SnapshotAsync"/> so that "nothing changed" includes its own tables and
/// <see cref="ForgedCallbacks"/> with the payloads its handler understands.
/// </summary>
/// <typeparam name="TModule">The module under test.</typeparam>
public abstract class SecurityContractTests<TModule>
    where TModule : IBotModule
{
    /// <summary>The Telegram account of the foreman the tests act as.</summary>
    protected const long ForemanAccount = 100;

    /// <summary>An account the directory has never seen.</summary>
    protected const long StrangerAccount = 999_001;

    /// <summary>The account of a second, unrelated foreman.</summary>
    protected const long OtherForemanAccount = 200;

    /// <summary>Makes the module as the Host would; a module with constructor arguments overrides this.</summary>
    protected abstract TModule CreateModule();

    /// <summary>
    /// What the composition root adds beside the platform and the module — the AI module, a canned model, a data
    /// directory — registered before <c>AddBotsCore</c>, whose registrations yield to them. Nothing by default.
    /// </summary>
    protected virtual void ConfigurePlatform(IServiceCollection services)
    {
    }

    /// <summary>
    /// Callback payloads to try as the foreman: by default the common actions with a subject id nobody owns, under the
    /// module's prefix. A module adds the payloads its handler really parses (with another person's real record id,
    /// which <see cref="ArrangeAsync"/> may create).
    /// </summary>
    protected virtual IReadOnlyList<string> ForgedCallbacks =>
    [
        $"{CreateModule().CallbackPrefix}:cancel:987654321",
        $"{CreateModule().CallbackPrefix}:confirm:987654321",
        $"{CreateModule().CallbackPrefix}:open:987654321",
        $"{CreateModule().CallbackPrefix}:pick:987654321",
    ];

    /// <summary>
    /// Other modules registered beside the one under test. A module that is a **viewer** of other modules' records
    /// — the office of part 17, the admin of 18 — has nothing to show without them, and a contract run against an
    /// empty screen proves nothing. Empty for every module that owns what it shows.
    /// </summary>
    protected virtual IReadOnlyList<IBotModule> Companions => [];

    /// <summary>Extra rows the module wants in place before the forged presses (another person's record, say).</summary>
    protected virtual Task ArrangeAsync(MasterDataHarness platform, UserInfo foreman, UserInfo other, ObjectInfo site) => Task.CompletedTask;

    /// <summary>
    /// A fingerprint of everything a forged press could change. The default counts the platform's business rows
    /// (audit trail, approvals, files, notifications queued) — a module adds its own tables by overriding and
    /// appending to the base value.
    /// </summary>
    protected virtual async Task<string> SnapshotAsync(MasterDataHarness platform)
    {
        await using NpgsqlConnection connection = await platform.OpenOwnerAsync();
        await using NpgsqlCommand command = new(
            """
            SELECT (SELECT count(*) FROM core.audit_log) || '/' || (SELECT count(*) FROM core.approvals) || '/'
                || (SELECT count(*) FROM core.files) || '/' || (SELECT count(*) FROM core.scheduled_jobs WHERE cron IS NULL)
            """,
            connection);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    [DatabaseFact]
    public async Task AStrangerGetsOnboardingAndNothingElseAsync()
    {
        await using Fixture fixture = await StartAsync(nameof(AStrangerGetsOnboardingAndNothingElseAsync));
        string before = await SnapshotAsync(fixture.Platform);

        await fixture.HandleAsync(TestUpdates.Text("привіт", StrangerAccount, StrangerAccount));
        await fixture.HandleAsync(TestUpdates.Photo("stranger-photo", StrangerAccount, StrangerAccount));
        await fixture.HandleAsync(TestUpdates.Callback($"{fixture.Module.CallbackPrefix}:open:1", StrangerAccount, StrangerAccount));

        // Every answer is the onboarding request; no flow started, no draft, no job, no file, no audit row.
        IReadOnlyList<string> answers = fixture.MessagesTo(StrangerAccount);
        Assert.Equal(3, answers.Count);
        Assert.All(answers, answer => Assert.Contains(fixture.Text("onboarding.contact.what"), answer, StringComparison.Ordinal));
        Assert.Null(await fixture.Platform.Drafts.FindAsync("main", fixture.Platform.Bots.Require("main"), StrangerAccount, CancellationToken.None));
        Assert.Equal(before, await SnapshotAsync(fixture.Platform));
    }

    [DatabaseFact]
    public async Task AnInactivePersonIsToldToContactTheAdministratorAndNothingElseAsync()
    {
        await using Fixture fixture = await StartAsync(nameof(AnInactivePersonIsToldToContactTheAdministratorAndNothingElseAsync));
        await fixture.Platform.Users.SetActiveAsync(fixture.Foreman.Id, false, actorUserId: null);
        await fixture.Platform.ReloadAsync();
        string before = await SnapshotAsync(fixture.Platform);

        await fixture.HandleAsync(TestUpdates.Text(fixture.Text(fixture.Module.MenuEntry.CaptionKey), ForemanAccount, ForemanAccount));
        await fixture.HandleAsync(TestUpdates.Photo("inactive-photo", ForemanAccount, ForemanAccount));

        // A deactivated person is back at onboarding — the contact request, then "contact the administrator" — and nowhere else.
        IReadOnlyList<string> answers = fixture.MessagesTo(ForemanAccount);
        Assert.Equal(2, answers.Count);
        Assert.All(answers, answer => Assert.True(
            answer.Contains(fixture.Text("onboarding.contact.what"), StringComparison.Ordinal)
            || answer.Contains(fixture.Text("onboarding.unknown_phone"), StringComparison.Ordinal),
            $"an inactive person was answered with something else: {answer}"));
        Assert.Null(await fixture.Platform.Drafts.FindAsync("main", fixture.Platform.Bots.Require("main"), ForemanAccount, CancellationToken.None));
        Assert.Equal(before, await SnapshotAsync(fixture.Platform));
    }

    [DatabaseFact]
    public async Task AForgedButtonChangesNothingAsync()
    {
        await using Fixture fixture = await StartAsync(nameof(AForgedButtonChangesNothingAsync));
        await ArrangeAsync(fixture.Platform, fixture.Foreman, fixture.Other, fixture.Site);
        string before = await SnapshotAsync(fixture.Platform);

        // Through the dispatcher, as a real press arrives: it is the dispatcher that answers Telegram and holds the boundary.
        List<IncomingUpdate> presses = [];
        foreach (string payload in ForgedCallbacks)
        {
            IncomingUpdate press = TestUpdates.Callback(payload, ForemanAccount, ForemanAccount);
            presses.Add(press);
            Assert.True(await fixture.Platform.Dispatcher.AcceptAsync(press, CancellationToken.None));
        }

        await fixture.WaitForHandledAsync(fixture.Platform.Bots.Require("main"), presses.Count, TimeSpan.FromSeconds(30));

        // Every press was answered (UI_KIT §3: within a second, always — with or without a toast), the boundary held, nothing moved.
        Assert.All(presses, press => Assert.Contains(
            fixture.Telegram.Answered,
            answer => answer == press.Callback!.Id || answer.StartsWith(press.Callback.Id + ":", StringComparison.Ordinal)));
        Assert.Equal(before, await SnapshotAsync(fixture.Platform));
        Assert.All(await fixture.ErrorCodesAsync(ForemanAccount), code => Assert.NotEqual("core.unhandled_failure", code));
    }

    [DatabaseFact]
    public async Task OversizeInputsAreRefusedBeforeAnyWorkAsync()
    {
        await using Fixture fixture = await StartAsync(nameof(OversizeInputsAreRefusedBeforeAnyWorkAsync));
        await fixture.HandleAsync(TestUpdates.Text(fixture.Text(fixture.Module.MenuEntry.CaptionKey), ForemanAccount, ForemanAccount));
        string before = await SnapshotAsync(fixture.Platform);
        int answered = fixture.MessagesTo(ForemanAccount).Count;

        // 2 001 characters where 2 000 is the most any step takes (InputReader.MaximumTextLength).
        await fixture.HandleAsync(TestUpdates.Text(new string('я', InputReader.MaximumTextLength + 1), ForemanAccount, ForemanAccount));
        Assert.True(fixture.MessagesTo(ForemanAccount).Count > answered, "an oversize text got no answer at all");
        Assert.Contains(fixture.Text("hint.text_too_long", InputReader.MaximumTextLength), fixture.MessagesTo(ForemanAccount)[^1], StringComparison.Ordinal);

        // 25 MB as Telegram reports it, and 80 megapixels: both refused from the update, before a download.
        answered = fixture.MessagesTo(ForemanAccount).Count;
        IncomingUpdate heavy = TestUpdates.Photo("heavy", ForemanAccount, ForemanAccount) with { Photos = [new IncomingPhoto("heavy", "heavy", 4000, 3000, 25L * 1024 * 1024)] };
        await fixture.HandleAsync(heavy);
        IncomingUpdate huge = TestUpdates.Photo("huge", ForemanAccount, ForemanAccount) with { Photos = [new IncomingPhoto("huge", "huge", 10_000, 8_000, 4L * 1024 * 1024)] };
        await fixture.HandleAsync(huge);
        IReadOnlyList<string> answers = fixture.MessagesTo(ForemanAccount);
        Assert.True(answers.Count >= answered + 2, "an oversize photo got no answer");
        Assert.All(answers.Skip(answered), answer => Assert.True(
            answer.Contains(fixture.Text("hint.photo_too_big", 12), StringComparison.Ordinal)
            || answer.Contains(fixture.Text("hint.photo_too_large", 30), StringComparison.Ordinal)
            || answer.Contains(fixture.Text("hint.photo_not_accepted"), StringComparison.Ordinal),
            $"unexpected answer to an oversize photo: {answer}"));

        Assert.Equal(before, await SnapshotAsync(fixture.Platform));
        Assert.Equal(0, fixture.Telegram.Downloads);
    }

    [DatabaseFact]
    public async Task AFloodFromOnePersonIsDroppedAndEverybodyElseIsServedAsync()
    {
        await using Fixture fixture = await StartAsync(nameof(AFloodFromOnePersonIsDroppedAndEverybodyElseIsServedAsync));
        long botId = fixture.Platform.Bots.Require("main");

        // A hundred messages within one ten-second window (the clock does not move): twenty are taken, eighty dropped,
        // the person is told once; the other foreman's five are all taken and all handled.
        int admitted = 0;
        for (int index = 0; index < 100; index++)
        {
            if (await fixture.Platform.Dispatcher.AcceptAsync(TestUpdates.Text($"flood {index.ToString(CultureInfo.InvariantCulture)}", ForemanAccount, ForemanAccount), CancellationToken.None))
            {
                admitted++;
            }
        }

        int otherAdmitted = 0;
        for (int index = 0; index < 5; index++)
        {
            if (await fixture.Platform.Dispatcher.AcceptAsync(TestUpdates.Text($"hello {index.ToString(CultureInfo.InvariantCulture)}", OtherForemanAccount, OtherForemanAccount), CancellationToken.None))
            {
                otherAdmitted++;
            }
        }

        Assert.Equal(20, admitted);
        Assert.Equal(5, otherAdmitted);
        await fixture.WaitForHandledAsync(botId, 25, TimeSpan.FromSeconds(30));

        // One notice to the flooder, not eighty.
        Assert.Equal(1, fixture.MessagesTo(ForemanAccount).Count(message => message.Contains(fixture.Text("flood.too_fast"), StringComparison.Ordinal)));
        // The other person heard from the bot for every message.
        Assert.True(fixture.MessagesTo(OtherForemanAccount).Count >= 5, "the other foreman was not served while somebody else flooded");
    }

    /// <summary>The platform with the module, a bot, two foremen on one object.</summary>
    protected async Task<Fixture> StartAsync(string purpose)
    {
        TModule module = CreateModule();
        MasterDataHarness platform = await MasterDataHarness.CreateAsync(
            purpose,
            clock: new ControllableClock(),
            bot: "main",
            modules: [module, .. Companions],
            services: ConfigurePlatform);
        ObjectInfo site = (await platform.Objects.CreateAsync(new NewObject("SEC", "Секурний"), actorUserId: null)).Value;

        // The person under test has to be able to open the module, or the contract tests the main menu instead.
        // A module whose menu entry names a role (the office of part 17, the admin of 18) is opened by that role;
        // everything else is a foreman's. The second person stays a foreman either way, because "somebody else's
        // record" is what the forged payloads are made of.
        string role = CreateModule().MenuEntry.Roles.Count > 0 ? CreateModule().MenuEntry.Roles[0] : RoleCodes.Foreman;
        UserInfo foreman = (await platform.Users.CreateAsync(new NewUser("Петро Прораб", "+380501234567", role, [site.Id], TelegramUserId: ForemanAccount), actorUserId: null)).Value;
        UserInfo other = (await platform.Users.CreateAsync(new NewUser("Іван Інший", "+380671234567", RoleCodes.Foreman, [site.Id], TelegramUserId: OtherForemanAccount), actorUserId: null)).Value;
        await platform.ReloadAsync();
        return new Fixture(platform, module, foreman, other, site);
    }

    /// <summary>What <see cref="StartAsync"/> built: the platform, the module, the people and the object.</summary>
    protected sealed class Fixture(MasterDataHarness platform, TModule module, UserInfo foreman, UserInfo other, ObjectInfo site) : IAsyncDisposable
    {
        public MasterDataHarness Platform { get; } = platform;

        public TModule Module { get; } = module;

        public UserInfo Foreman { get; } = foreman;

        public UserInfo Other { get; } = other;

        public ObjectInfo Site { get; } = site;

        public FakeTelegramTransport Telegram => Platform.Transport!;

        /// <summary>One update through the engine, as the dispatcher would hand it over.</summary>
        public Task HandleAsync(IncomingUpdate update) => Platform.Engine.HandleAsync(update, CancellationToken.None);

        public string Text(string key, params object?[] arguments) => Platform.Texts.Resolve(key, Languages.Default, arguments);

        /// <summary>What one chat has been sent so far, oldest first, as the person reads it (the renderer's HTML decoded).</summary>
        public IReadOnlyList<string> MessagesTo(long chatId) =>
            [.. Telegram.Sent.Where(message => message.ChatId == chatId).Select(static message => WebUtility.HtmlDecode(message.Message.Text))];

        /// <summary>The error codes the dispatcher recorded for a chat's updates.</summary>
        public async Task<IReadOnlyList<string>> ErrorCodesAsync(long chatId)
        {
            await using NpgsqlConnection connection = await Platform.OpenOwnerAsync();
            await using NpgsqlCommand command = new("SELECT error_code FROM core.tg_updates WHERE chat_id = @chat AND error_code IS NOT NULL", connection);
            command.Parameters.AddWithValue("chat", chatId);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
            List<string> codes = [];
            while (await reader.ReadAsync())
            {
                codes.Add(reader.GetString(0));
            }

            return codes;
        }

        /// <summary>Waits until the dispatcher has handled <paramref name="count"/> updates of the bot.</summary>
        public async Task WaitForHandledAsync(long botId, int count, TimeSpan budget)
        {
            DateTime deadline = DateTime.UtcNow + budget;
            while (DateTime.UtcNow < deadline)
            {
                await using NpgsqlConnection connection = await Platform.OpenOwnerAsync();
                await using NpgsqlCommand command = new("SELECT count(*) FROM core.tg_updates WHERE bot_id = @bot AND handled_at IS NOT NULL", connection);
                command.Parameters.AddWithValue("bot", botId);
                if ((long)(await command.ExecuteScalarAsync())! >= count)
                {
                    return;
                }

                await Task.Delay(50);
            }

            Assert.Fail($"fewer than {count} updates were handled within {budget}");
        }

        public ValueTask DisposeAsync() => Platform.DisposeAsync();
    }
}
