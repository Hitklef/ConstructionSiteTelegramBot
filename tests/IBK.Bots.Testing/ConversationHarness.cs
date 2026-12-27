using System.Net;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Testing;

/// <summary>
/// One foreman, one chat, one bot and the real engine behind them (plan/08 §7). A test says what the person did —
/// typed this, tapped that, sent a photo — and reads back the message they would be looking at, so what it asserts is
/// what a person on a building site would see rather than a call that was made on the way there.
/// Everything is real except Telegram: the database, the draft table, the caches, the localisation and the settings
/// are the platform's own, which is the only way the acceptance criteria of a conversation can be believed.
/// </summary>
public sealed class ConversationHarness : IAsyncDisposable
{
    public const string BotName = "main";

    public const long Chat = 100;

    /// <summary>The Telegram account of the foreman this harness is about.</summary>
    public const long Account = 100;

    public const string Phone = "+380501234567";

    private ConversationHarness(MasterDataHarness platform, UserInfo person, IReadOnlyList<ObjectInfo> sites)
    {
        Platform = platform;
        User = person;
        Sites = sites;
    }

    /// <summary>The platform underneath: the database, the caches, the administration services, the fake Telegram.</summary>
    public MasterDataHarness Platform { get; }

    /// <summary>The foreman, as the directory last described him.</summary>
    public UserInfo User { get; private set; }

    public IReadOnlyList<ObjectInfo> Sites { get; }

    /// <summary>The object the flows are about when there is only one.</summary>
    public ObjectInfo Site => Sites[0];

    public ControllableClock Clock => Platform.Clock!;

    public FakeTelegramTransport Telegram => Platform.Transport!;

    public ConversationEngine Engine => Platform.Engine;

    public DraftStore Drafts => Platform.Drafts;

    public IdleSweeper Sweeper => Platform.Sweeper;

    public IUserAdministration Users => Platform.Users;

    public IObjectAdministration Objects => Platform.Objects;

    /// <summary>The write side of the settings — how a test switches a policy the way an admin would.</summary>
    public ISettingsAdministration Settings => Platform.SettingsAdministration;

    /// <summary>Everything the person was sent, as they would read it — the HTML the renderer escaped, decoded again.</summary>
    public IReadOnlyList<string> Messages => [.. Telegram.Sent.Select(static message => Read(message.Message))];

    /// <summary>The message on the person's screen.</summary>
    public string Last => Messages.Count > 0 ? Messages[^1] : string.Empty;

    /// <summary>The keyboard under it; <see langword="null"/> when the screen left the previous one in place.</summary>
    public ReplyKeyboard? Keyboard => Telegram.Sent.LastOrDefault(static message => message.Message.ReplyKeyboard is not null)?.Message.ReplyKeyboard;

    /// <summary>The captions of that keyboard, flattened — what a thumb can actually reach.</summary>
    public IReadOnlyList<string> Buttons => [.. Keyboard?.Rows.SelectMany(static row => row) ?? []];

    /// <summary>A platform text in the person's own language; a test never hard-codes a sentence somebody may reword.</summary>
    public string Text(string key, params object?[] arguments) => Platform.Texts.Resolve(key, User.Language, arguments);

    /// <summary>
    /// A migrated database, one bot, one active foreman with <paramref name="sites"/> objects, and the demo flow of
    /// <see cref="DemoFlow"/> in the menu.
    /// </summary>
    /// <param name="purpose">Names the test database, so a failure says which test left it behind.</param>
    /// <param name="sites">How many objects the foreman is assigned to; one means the picker skips itself.</param>
    /// <param name="complete">What ✅ does, when the test wants to watch it happen.</param>
    /// <param name="reminder">A reminder kind the demo module contributes, for the tests of part 10.</param>
    /// <param name="clock">A clock of the test's own, when it needs to start somewhere in particular.</param>
    public static async Task<ConversationHarness> StartAsync(
        string purpose,
        int sites = 1,
        Func<FlowContext, CancellationToken, Task<FlowResult>>? complete = null,
        IReminderKind? reminder = null,
        ControllableClock? clock = null)
    {
        MasterDataHarness platform = await MasterDataHarness.CreateAsync(
            purpose,
            clock: clock ?? new ControllableClock(),
            bot: BotName,
            modules: [new DemoModule(complete, reminder), new ClarifyingModule()]);

        List<ObjectInfo> objects = [];
        string[] names = ["Соняшник", "Волошка", "Барвінок"];
        for (int index = 0; index < sites; index++)
        {
            objects.Add((await platform.Objects.CreateAsync(
                new NewObject($"S{index.ToString(System.Globalization.CultureInfo.InvariantCulture)}", names[index % names.Length]),
                actorUserId: null)).Value);
        }

        UserInfo person = (await platform.Users.CreateAsync(
            new NewUser("Петро Прораб", Phone, RoleCodes.Foreman, [.. objects.Select(static site => site.Id)], TelegramUserId: Account),
            actorUserId: null)).Value;

        await platform.ReloadAsync();
        return new ConversationHarness(platform, platform.UserDirectory.FindById(person.Id)!, objects);
    }

    /// <summary>The person typed something; a leading slash makes it a command, exactly as the transport decides.</summary>
    public Task SendAsync(string text) =>
        text.StartsWith('/')
            ? HandleAsync(Command(text))
            : HandleAsync(TestUpdates.Text(text, Chat, Account, BotName));

    public Task PhotoAsync(string fileId, string? caption = null) =>
        HandleAsync(TestUpdates.Photo(fileId, Chat, Account, bot: BotName) with { Text = caption });

    /// <summary>The person shared a contact card; <paramref name="owner"/> says whose card it is.</summary>
    public Task ContactAsync(string phone, long? owner) =>
        HandleAsync(TestUpdates.Contact(phone, owner, Chat, Account, BotName));

    /// <summary>
    /// Somebody the directory has never seen writes to the bot, in the language their client reports. They get a chat
    /// of their own, because in Telegram a private chat's id is the account's id.
    /// </summary>
    public Task StrangerAsync(string text, long account, string? language = null) =>
        HandleAsync(TestUpdates.Text(text, account, account, BotName) with { Language = language });

    /// <summary>A stranger sharing a contact — the whole of onboarding but the last step.</summary>
    public Task StrangerContactAsync(string phone, long account, long? owner, string? language = null) =>
        HandleAsync(TestUpdates.Contact(phone, owner, account, account, BotName) with { Language = language });

    /// <summary>An inline button press, routed by its prefix exactly as the dispatcher routes one. Returns the toast.</summary>
    public Task<string?> TapAsync(string callbackData) => TapAsAsync(callbackData, Account);

    /// <summary>
    /// The same press from another Telegram account — a payload somebody forwarded, or simply kept. The chat is
    /// theirs, as it is in Telegram, so what the handler must not do is act on the row the id names (SECURITY §4).
    /// </summary>
    public async Task<string?> TapAsAsync(string callbackData, long account)
    {
        IncomingUpdate update = TestUpdates.Callback(callbackData, account, account, BotName);
        CallbackRouter router = Platform.Services.GetRequiredService<CallbackRouter>();
        return router.TryRoute(update, out ICallbackHandler? handler, out CallbackData? data)
            ? await handler!.HandleAsync(data!, update, CancellationToken.None)
            : null;
    }

    /// <summary>The language switch of Help, pressed.</summary>
    public async Task SetLanguageAsync(string language)
    {
        await TapAsync(CoreCallbacks.Language(language));
        Refresh();
    }

    /// <summary>From wherever the person is to the first screen of a flow, the way a thumb gets there.</summary>
    public async Task StartFlowAsync(string menuKey = DemoFlow.Menu)
    {
        await SendAsync("/start");
        await SendAsync(Platform.Texts.Resolve(menuKey, User.Language));
    }

    /// <summary>Another person in the directory — an admin to be told about, or a foreman waiting to be bound.</summary>
    public async Task<UserInfo> AddPersonAsync(string name, string phone, string roleCode, long? telegramUserId = null)
    {
        UserInfo person = (await Users.CreateAsync(
            new NewUser(name, phone, roleCode, TelegramUserId: telegramUserId),
            actorUserId: null)).Value;
        await Platform.ReloadAsync();
        return person;
    }

    /// <summary>The draft of this chat as the table has it — read past the cache, which is the point after a restart.</summary>
    public Task<DraftState?> DraftAsync() =>
        Drafts.FindAsync(BotName, Platform.Bots.Require(BotName), Chat, CancellationToken.None);

    /// <summary>The process died and came back; Telegram and the clock did not.</summary>
    public async Task RestartAsync()
    {
        await Platform.RestartAsync();
        Refresh();
    }

    /// <summary>Re-reads the caches, after a setting or a person was changed behind the engine's back.</summary>
    public async Task ReloadAsync()
    {
        await Platform.ReloadAsync();
        Refresh();
    }

    public ValueTask DisposeAsync() => Platform.DisposeAsync();

    private Task HandleAsync(IncomingUpdate update) => Engine.HandleAsync(update, CancellationToken.None);

    private void Refresh() => User = Platform.UserDirectory.FindById(User.Id) ?? User;

    private static IncomingUpdate Command(string text)
    {
        string body = text[1..];
        int space = body.IndexOf(' ', StringComparison.Ordinal);
        return space < 0
            ? TestUpdates.Command(body, null, Chat, Account, BotName)
            : TestUpdates.Command(body[..space], body[(space + 1)..].Trim(), Chat, Account, BotName);
    }

    /// <summary>
    /// The message as a phone renders it. The renderer escapes everything a person or an object name contributed
    /// (UI_KIT §2), so a test that compared the raw payload would be asserting on <c>&amp;#39;</c> rather than on the
    /// apostrophe in "об'єкт".
    /// </summary>
    private static string Read(OutgoingMessage message) => WebUtility.HtmlDecode(message.Text);
}
