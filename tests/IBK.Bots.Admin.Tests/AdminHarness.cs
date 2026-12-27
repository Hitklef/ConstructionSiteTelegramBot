using System.Net;
using IBK.Bots.Admin.Infrastructure;
using IBK.Bots.Ai.DependencyInjection;
using IBK.Bots.Ai.Runtime;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Core.Files;
using IBK.Bots.Staffing.Infrastructure;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Admin.Tests;

/// <summary>
/// The panel with something to administer (plan/18 §7). It is registered beside the staffing module for two
/// reasons: an access screen needs a module with an access switch, and a reminder screen needs a kind — staffing is
/// the one module in release 1 that has both. The administrator is the person under test; a foreman is here to be
/// refused, and a second person exists to be invited.
/// </summary>
internal sealed class AdminHarness : IAsyncDisposable
{
    public const string Bot = "main";

    /// <summary>The administrator's Telegram account and chat.</summary>
    public const long Account = 500;

    /// <summary>A foreman — the one who must never see ⚙️ and whose presses must do nothing.</summary>
    public const long ForemanAccount = 100;

    private readonly string _dataDirectory;

    private AdminHarness(MasterDataHarness platform, string dataDirectory)
    {
        Platform = platform;
        _dataDirectory = dataDirectory;
    }

    public MasterDataHarness Platform { get; }

    public UserInfo Admin { get; private set; } = null!;

    public UserInfo Foreman { get; private set; } = null!;

    /// <summary>Somebody created but never bound — the person an invitation is for.</summary>
    public UserInfo Newcomer { get; private set; } = null!;

    public ObjectInfo Site { get; private set; } = null!;

    public ControllableClock Clock => Platform.Clock!;

    public FakeTelegramTransport Telegram => Platform.Transport!;

    public AdminService Service => Platform.Services.GetRequiredService<AdminService>();

    public IInvites Invites => Platform.Services.GetRequiredService<IInvites>();

    public ISettings Settings => Platform.Services.GetRequiredService<ISettings>();

    /// <summary>Everything the administrator was sent, oldest first.</summary>
    public IReadOnlyList<string> Messages => MessagesTo(Account);

    public string Last => Messages.Count > 0 ? Messages[^1] : string.Empty;

    /// <summary>The captions of the bottom keyboard the administrator last got.</summary>
    public IReadOnlyList<string> Buttons =>
    [
        .. Telegram.Sent
            .LastOrDefault(static message => message.ChatId == Account && message.Message.ReplyKeyboard is not null)
            ?.Message.ReplyKeyboard!.Rows.SelectMany(static row => row) ?? [],
    ];

    /// <summary>The buttons under the last message that has any.</summary>
    public IReadOnlyList<InlineButton> Inline =>
    [
        .. Telegram.Sent
            .LastOrDefault(static message => message.ChatId == Account && message.Message.InlineKeyboard is not null)
            ?.Message.InlineKeyboard!.Rows.SelectMany(static row => row) ?? [],
    ];

    public string Text(string key, params object?[] arguments) => Platform.Texts.Resolve(key, Admin.Language, arguments);

    /// <summary>Whether anything the administrator was sent contains this text.</summary>
    public bool Said(string text) => Messages.Any(message => message.Contains(text, StringComparison.Ordinal));

    public static async Task<AdminHarness> StartAsync(string purpose, ControllableClock? clock = null)
    {
        string dataDirectory = Path.Combine(Path.GetTempPath(), "ibk-admin-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDirectory);

        MasterDataHarness platform = await MasterDataHarness.CreateAsync(
            purpose,
            clock: clock ?? new ControllableClock(new DateTimeOffset(2026, 9, 21, 6, 0, 0, TimeSpan.Zero)),
            bot: Bot,
            modules: [new StaffingModule(), new AdminModule()],
            services: services => Configure(services, new FakeAiRuntime(), dataDirectory));

        AdminHarness harness = new(platform, dataDirectory);
        ObjectInfo site = (await platform.Objects.CreateAsync(new NewObject("SON", "Соняшник"), actorUserId: null)).Value!;
        harness.Site = site;
        harness.Foreman = (await platform.Users.CreateAsync(
            new NewUser("Петро Прораб", "+380501234567", RoleCodes.Foreman, [site.Id], TelegramUserId: ForemanAccount),
            actorUserId: null)).Value!;
        harness.Admin = (await platform.Users.CreateAsync(
            new NewUser("Марія Адмін", "+380931234567", RoleCodes.Admin, [site.Id], TelegramUserId: Account),
            actorUserId: null)).Value!;
        harness.Newcomer = (await platform.Users.CreateAsync(
            new NewUser("Іван Новий", "+380671234567", RoleCodes.Foreman, [site.Id]),
            actorUserId: null)).Value!;
        await platform.ReloadAsync();
        harness.Refresh();
        return harness;
    }

    /// <summary>What the composition root adds beside the platform and the modules; shared with the contract suites.</summary>
    public static void Configure(IServiceCollection services, FakeAiRuntime model, string dataDirectory)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.Configure<StorageOptions>(options => options.DataDirectory = dataDirectory);
        // The forms of 2026-10-06 are keyboard buttons that open the Mini App; without a base address there are none.
        services.Configure<MiniAppOptions>(static options => options.BaseUrl = "https://bot.test");
        services.AddSingleton<IDrive>(_ => new FakeDrive());
        services.AddSingleton<IAiRuntime>(model);
        services.AddBotsAi();

        // Something for the panel to borrow. In the running binary this is the office module's 📊 Звіти; here it is a
        // stand-in, because what part 18 adds is that the panel renders somebody else's operation at all — not which
        // one. The flow is taken lazily: the registry of operations is built from the same graph as the flows.
        services.AddSingleton<IModuleOperation>(static provider => new BorrowedOperation(
            new Lazy<IFlow>(() => provider.GetServices<IFlow>().First(flow => flow.ModuleCode == ModuleCodes.Staffing))));
    }

    public Task SendAsync(string text) => SendAsAsync(text, Account);

    public Task SendAsAsync(string text, long account) =>
        text.StartsWith('/')
            ? HandleAsync(TestUpdates.Command(text[1..], null, account, account, Bot))
            : HandleAsync(TestUpdates.Text(text, account, account, Bot));

    /// <summary><c>/start inv_…</c> — somebody opening an invitation link, which is how one is ever seen.</summary>
    public Task StartWithAsync(string payload, long account) =>
        HandleAsync(TestUpdates.Command("start", payload, account, account, Bot));

    /// <summary>The 📱 button: the person hands over their own contact card, which is what binds them.</summary>
    public Task ShareContactAsync(string phone, long account) =>
        HandleAsync(TestUpdates.Contact(phone, account, account, account, Bot));

    /// <summary>
    /// The administrator sends somebody else's card from the phone book (📎 → Контакт) — what fills the new-person
    /// form. <paramref name="owner"/> is that person's Telegram account, or null for a number not on Telegram.
    /// </summary>
    public Task SendContactAsync(string phone, long? owner, string firstName, string? lastName) =>
        HandleAsync(TestUpdates.Contact(phone, owner, Account, Account, Bot, firstName, lastName));

    /// <summary>The administrator chose somebody in Telegram's picker (the 📇 Обрати в Telegram button of the person form).</summary>
    public Task PickUserAsync(long sharedUserId, string? firstName, string? lastName, string? username) =>
        HandleAsync(TestUpdates.SharedUser(sharedUserId, firstName, lastName, username, Account, Account, Bot));

    /// <summary>A Mini App form answered into the chat: the form's id and its values, as the page would send them.</summary>
    public Task SendFormAsync(string form, object values) =>
        HandleAsync(TestUpdates.WebAppData(
            System.Text.Json.JsonSerializer.Serialize(new { form, values }),
            "form",
            Account,
            Account,
            Bot));

    /// <summary>What is not a form at all: the raw payload, as a page that misbehaved would send it.</summary>
    public Task SendRawFormAsync(string data) =>
        HandleAsync(TestUpdates.WebAppData(data, "form", Account, Account, Bot));

    /// <summary>
    /// The page a bottom-keyboard button opens in the Mini App, or null when no button has one — without the launch
    /// ticket the engine puts on it for the person (<see cref="TicketOf"/>), so a test reads the route.
    /// </summary>
    public string? WebAppOf(string caption) => Split(RawWebAppOf(caption)).Page;

    /// <summary>The launch ticket on a bottom-keyboard button's address (plan/20 §4 revision 2026-10-06), or null.</summary>
    public string? TicketOf(string caption) => Split(RawWebAppOf(caption)).Ticket;

    private string? RawWebAppOf(string caption) =>
        Telegram.Sent
            .LastOrDefault(static message => message.ChatId == Account && message.Message.ReplyKeyboard is not null)
            ?.Message.ReplyKeyboard!.WebApps.GetValueOrDefault(caption);

    private static (string? Page, string? Ticket) Split(string? url)
    {
        if (url is null)
        {
            return (null, null);
        }

        foreach (string marker in new[] { "?" + LaunchTicket.QueryName + "=", "&" + LaunchTicket.QueryName + "=" })
        {
            int at = url.IndexOf(marker, StringComparison.Ordinal);
            if (at >= 0)
            {
                int end = url.IndexOfAny(['&', '#'], at + marker.Length);
                string ticket = Uri.UnescapeDataString(end < 0 ? url[(at + marker.Length)..] : url[(at + marker.Length)..end]);
                string rest = end < 0 ? string.Empty : url[end..];
                string page = marker[0] == '?' && rest.StartsWith('&') ? url[..at] + "?" + rest[1..] : url[..at] + rest;
                return (page, ticket);
            }
        }

        return (url, null);
    }

    /// <summary>From wherever the person is to ⚙️ Адмін.</summary>
    public async Task OpenAsync(long account = Account)
    {
        await SendAsAsync("/start", account);
        await SendAsAsync(Platform.Texts.Resolve(AdminTexts.Menu, Admin.Language), account);
    }

    /// <summary>⚙️ → one of the sections, by the caption an administrator reads.</summary>
    public async Task SectionAsync(string captionKey)
    {
        await OpenAsync();
        await SendAsync(Text(captionKey));
    }

    /// <summary>An inline button press, routed by its prefix exactly as the dispatcher routes one.</summary>
    public Task<string?> TapAsync(string callbackData) => TapAsAsync(callbackData, Account);

    public async Task<string?> TapAsAsync(string callbackData, long account, int? messageId = null)
    {
        IncomingUpdate update = TestUpdates.Callback(callbackData, account, account, Bot, messageId);
        CallbackRouter router = Platform.Services.GetRequiredService<CallbackRouter>();
        return router.TryRoute(update, out ICallbackHandler? handler, out CallbackData? data)
            ? await handler!.HandleAsync(data!, update, CancellationToken.None)
            : null;
    }

    /// <summary>
    /// A button under the screen that is on the administrator's phone, pressed by the caption they read — under the
    /// message the engine remembers as that screen, the only one whose buttons count (a copy further up the chat is
    /// refused). Fails with the captions that are there when the one asked for is not.
    /// </summary>
    public async Task<string?> PressAsync(string caption)
    {
        InlineButton? button = Inline.FirstOrDefault(candidate => candidate.Caption == caption);
        Assert.True(button is not null, $"No «{caption}» under the card; there are: {string.Join(" | ", Inline.Select(static candidate => candidate.Caption))}");
        return await TapAsAsync(button.CallbackData, Account, ScreenMessageId);
    }

    /// <summary>The message the administrator's current screen was sent as, when it has buttons under it.</summary>
    public int? ScreenMessageId => Platform.Drafts.Peek(Platform.Bots.Require(Bot), Account)?.ScreenMessageId;

    /// <summary>The captions under the card on screen, for assertions that read like the screen.</summary>
    public IReadOnlyList<string> InlineCaptions => [.. Inline.Select(static button => button.Caption)];

    public async Task ReloadAsync()
    {
        await Platform.ReloadAsync();
        Refresh();
    }

    /// <summary>
    /// Everything one chat was sent, oldest first, as the person reads it: Telegram turns the renderer's entities back
    /// into characters, so «об&amp;#39;єкт» on the wire is «об'єкт» on the screen and in these assertions.
    /// </summary>
    public IReadOnlyList<string> MessagesTo(long account) =>
        [.. Telegram.Sent.Where(message => message.ChatId == account).Select(static message => WebUtility.HtmlDecode(message.Message.Text))];

    private Task HandleAsync(IncomingUpdate update) =>
        Platform.Services.GetRequiredService<IUpdateHandler>().HandleAsync(update, CancellationToken.None);

    /// <summary>The cache has been reloaded; the harness's own copies of the people must not be stale.</summary>
    private void Refresh()
    {
        IUserDirectory users = Platform.UserDirectory;
        Admin = users.FindByTelegramUserId(Account) ?? Admin;
        Foreman = users.FindByTelegramUserId(ForemanAccount) ?? Foreman;
        Newcomer = users.All().FirstOrDefault(person => person.Id == Newcomer.Id) ?? Newcomer;
        Site = Platform.ObjectDirectory.FindById(Site.Id) ?? Site;
    }

    /// <summary>An operation another module contributed, so the panel has one to render (plan/18 §4).</summary>
    internal sealed class BorrowedOperation(Lazy<IFlow> flow) : IModuleOperation
    {
        /// <summary>The caption an administrator reads; borrowed from the module that lent the flow.</summary>
        public const string Caption = "staffing.menu";

        public string Code => "staffing.borrowed";

        public string ModuleCode => ModuleCodes.Staffing;

        public IReadOnlyList<string> AllowedRoles => [RoleCodes.Admin];

        public string CaptionKey => Caption;

        public IFlow Flow => flow.Value;
    }

    /// <summary>One number out of the database, as the owner role sees it.</summary>
    public async Task<long> CountAsync(string sql)
    {
        await using Npgsql.NpgsqlConnection connection = await Platform.OpenOwnerAsync();
        await using Npgsql.NpgsqlCommand command = new(sql, connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    public async ValueTask DisposeAsync()
    {
        await Platform.DisposeAsync();
        try
        {
            Directory.Delete(_dataDirectory, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
            // The test never wrote a file; nothing to tidy.
        }
    }
}
