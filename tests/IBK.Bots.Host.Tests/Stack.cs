using System.Globalization;
using System.Net;
using IBK.Bots.Admin.Infrastructure;
using IBK.Bots.Ai.DependencyInjection;
using IBK.Bots.Ai.Runtime;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Core.Files;
using IBK.Bots.Expenses.Infrastructure;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Infrastructure;
using IBK.Bots.Office.Infrastructure;
using IBK.Bots.Reporting;
using IBK.Bots.Staffing.Infrastructure;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace IBK.Bots.Host.Tests;

/// <summary>
/// The Host's composition on the test database: the five real modules on one bot, a fake Telegram, a fake AI runtime,
/// a fake invoice reader and a fake Drive, and four people — a foreman with one object, a foreman with none yet, an
/// office user and an administrator. Shared by the whole-system smoke suite and the full walkthrough (2026-10-15).
/// </summary>
internal sealed class Stack : IAsyncDisposable
{
    public const string Bot = "main";

    public const long ForemanAccount = 100;

    public const long BusyForemanAccount = 101;

    public const long OfficeAccount = 300;

    public const long AdminAccount = 500;

    private readonly string _dataDirectory;

    private Stack(MasterDataHarness platform, FakeAiRuntime model, FakeInvoiceRecognition reader, string dataDirectory)
    {
        Platform = platform;
        Model = model;
        Reader = reader;
        _dataDirectory = dataDirectory;
    }

    public MasterDataHarness Platform { get; }

    /// <summary>The canned Claude: every answer a test wants the model to give is queued here first.</summary>
    public FakeAiRuntime Model { get; }

    /// <summary>The canned reading of a photographed delivery note.</summary>
    public FakeInvoiceRecognition Reader { get; }

    public UserInfo Foreman { get; private set; } = null!;

    public UserInfo BusyForeman { get; private set; } = null!;

    public UserInfo Office { get; private set; } = null!;

    public UserInfo Admin { get; private set; } = null!;

    public ObjectInfo Site { get; private set; } = null!;

    public FakeTelegramTransport Telegram => Platform.Transport!;

    public static async Task<Stack> StartAsync(string purpose)
    {
        string dataDirectory = Path.Combine(Path.GetTempPath(), "ibk-smoke-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDirectory);
        FakeAiRuntime model = new();
        FakeInvoiceRecognition reader = new();

        MasterDataHarness platform = await MasterDataHarness.CreateAsync(
            purpose,
            clock: new ControllableClock(new DateTimeOffset(2026, 9, 21, 6, 0, 0, TimeSpan.Zero)),
            bot: Bot,
            modules: [new ExpensesModule(), new StaffingModule(), new MaterialsModule(), new OfficeModule(), new AdminModule()],
            services: services =>
            {
                services.Configure<StorageOptions>(options => options.DataDirectory = dataDirectory);
                services.Configure<MiniAppOptions>(static options => options.BaseUrl = "https://bot.test");
                services.AddSingleton<IDrive>(_ => new FakeDrive());
                services.AddSingleton<IAiRuntime>(model);
                services.AddSingleton<IInvoiceRecognition>(reader);
                services.AddBotsAi();
                services.AddBotsReporting();
            });

        Stack stack = new(platform, model, reader, dataDirectory);
        stack.Site = (await platform.Objects.CreateAsync(new NewObject("SON", "Соняшник"), actorUserId: null)).Value;
        stack.Foreman = (await platform.Users.CreateAsync(new NewUser("Петро Прораб", "+380501234567", RoleCodes.Foreman, [stack.Site.Id], TelegramUserId: ForemanAccount), actorUserId: null)).Value;
        stack.BusyForeman = (await platform.Users.CreateAsync(new NewUser("Микола Прораб", "+380501234568", RoleCodes.Foreman, [], TelegramUserId: BusyForemanAccount), actorUserId: null)).Value;
        stack.Office = (await platform.Users.CreateAsync(new NewUser("Олена ПТО", "+380931234567", RoleCodes.Office, [stack.Site.Id], TelegramUserId: OfficeAccount), actorUserId: null)).Value;
        stack.Admin = (await platform.Users.CreateAsync(new NewUser("Оксана Адмін", "+380441234567", RoleCodes.Admin, [stack.Site.Id], TelegramUserId: AdminAccount), actorUserId: null)).Value;
        await platform.ReloadAsync();
        return stack;
    }

    /// <summary>Creates <paramref name="count"/> objects with distinct names and assigns them to a person.</summary>
    public async Task<IReadOnlyList<ObjectInfo>> AssignObjectsAsync(long account, int count)
    {
        UserInfo person = Platform.UserDirectory.All().Single(user => user.TelegramUserId == account);
        List<ObjectInfo> sites = [];
        for (int index = 0; index < count; index++)
        {
            string code = "O" + index.ToString("00", CultureInfo.InvariantCulture);
            sites.Add((await Platform.Objects.CreateAsync(new NewObject(code, $"Об'єкт {(char)('А' + index)}"), actorUserId: null)).Value);
        }

        await Platform.Users.AssignObjectsAsync(person.Id, [.. sites.Select(static site => site.Id)], actorUserId: null);
        await Platform.ReloadAsync();
        return sites;
    }

    public string Text(string key, params object?[] arguments) => Platform.Texts.Resolve(key, Languages.Default, arguments);

    /// <summary>A Mini App form answered into the chat, as the page would send it.</summary>
    public Task FormAsync(object values, string form, long account) =>
        HandleAsync(TestUpdates.WebAppData(System.Text.Json.JsonSerializer.Serialize(new { form, values }), "form", account, account, Bot));

    public Task SendAsync(string text, long account) =>
        text.StartsWith('/')
            ? HandleAsync(TestUpdates.Command(text[1..], null, account, account, Bot))
            : HandleAsync(TestUpdates.Text(text, account, account, Bot));

    /// <summary>The person sends a workbook as a file; the fake Telegram serves it from disk when asked.</summary>
    public Task DocumentAsync(string[][] rows, long account, WorkbookLayout layout = WorkbookLayout.Excel) =>
        FileAsync(TestWorkbook.Save([.. rows.Select(static row => (IReadOnlyList<string>)row)], _dataDirectory, layout), account);

    /// <summary>The person sends something that only calls itself a workbook.</summary>
    public Task NotAWorkbookAsync(byte[] content, long account) =>
        FileAsync(TestWorkbook.SaveBytes(content, _dataDirectory), account);

    /// <summary>The person sends one photograph; a file on disk stands in for it, its content never read by anybody but the fake reader.</summary>
    public Task PhotoAsync(string uniqueId, long account)
    {
        string path = Path.Combine(_dataDirectory, uniqueId + ".jpg");
        if (!File.Exists(path))
        {
            File.WriteAllBytes(path, [0xFF, 0xD8, 0xFF, 0xDB, 0x00, 0x01, 0xFF, 0xD9]);
        }

        Telegram.Serve(uniqueId, path);
        return HandleAsync(TestUpdates.Photo(uniqueId, account, account, bot: Bot));
    }

    private Task FileAsync(string path, long account)
    {
        string fileId = "doc-" + Path.GetFileNameWithoutExtension(path);
        Telegram.Serve(fileId, path);
        return HandleAsync(TestUpdates.Document(
            fileId,
            "vidomist.xlsx",
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            new FileInfo(path).Length,
            account,
            account,
            Bot));
    }

    public IReadOnlyList<string> Messages(long account) =>
        [.. Telegram.Sent.Where(message => message.ChatId == account).Select(static message => WebUtility.HtmlDecode(message.Message.Text))];

    /// <summary>The files this chat was sent.</summary>
    public IReadOnlyList<SentDocument> Documents(long account) =>
        [.. Telegram.Documents.Where(document => document.ChatId == account)];

    /// <summary>A role as the admin panel writes it on a button: its sign and its name.</summary>
    public string Role(string roleCode) => AdminCards.RoleSign(roleCode) + " " + Text(RoleCodes.NameKey(roleCode));

    /// <summary>The buttons under the last message this chat got that has any.</summary>
    public IReadOnlyList<InlineButton> Inline(long account) =>
        [.. Telegram.Sent.LastOrDefault(message => message.ChatId == account && message.Message.InlineKeyboard is not null)?.Message.InlineKeyboard!.Rows.SelectMany(static row => row) ?? []];

    public IReadOnlyList<string> InlineCaptions(long account) => [.. Inline(account).Select(static button => button.Caption)];

    /// <summary>A button under the card on screen, pressed by its caption, under the message the engine knows as it.</summary>
    public async Task PressAsync(string caption, long account)
    {
        InlineButton? button = Inline(account).FirstOrDefault(candidate => candidate.Caption == caption);
        Assert.True(button is not null, $"No «{caption}» under the card; there are: {string.Join(" | ", InlineCaptions(account))}");
        await TapAsync(button.CallbackData, account, Platform.Drafts.Peek(Platform.Bots.Require(Bot), account)?.ScreenMessageId);
    }

    /// <summary>An inline button press, routed by its prefix exactly as the dispatcher routes one.</summary>
    public async Task<string?> TapAsync(string callbackData, long account, int? messageId = null)
    {
        IncomingUpdate update = TestUpdates.Callback(callbackData, account, account, Bot, messageId);
        CallbackRouter router = Platform.Services.GetRequiredService<CallbackRouter>();
        return router.TryRoute(update, out ICallbackHandler? handler, out CallbackData? data)
            ? await handler!.HandleAsync(data!, update, CancellationToken.None)
            : null;
    }

    public string Last(long account) => Messages(account) is { Count: > 0 } messages ? messages[^1] : string.Empty;

    public IReadOnlyList<string> Buttons(long account) =>
        [.. Telegram.Sent.LastOrDefault(message => message.ChatId == account && message.Message.ReplyKeyboard is not null)?.Message.ReplyKeyboard!.Rows.SelectMany(static row => row) ?? []];

    /// <summary>The Mini App address of a bottom-keyboard button of this chat's last keyboard, ticket and all; null for a plain button.</summary>
    public string? WebAppOf(string caption, long account) =>
        Telegram.Sent
            .LastOrDefault(message => message.ChatId == account && message.Message.ReplyKeyboard is not null)
            ?.Message.ReplyKeyboard!.WebApps.GetValueOrDefault(caption);

    public Task<DraftState?> DraftAsync(long account) =>
        Platform.Drafts.FindAsync(Bot, Platform.Bots.Require(Bot), account, CancellationToken.None);

    /// <summary>A page of the Mini App, rendered by its provider for the person of this account — what the shell would draw.</summary>
    public async Task<MiniAppPage> PageAsync(string route, long account, params (string Name, string Value)[] query)
    {
        UserInfo person = Platform.UserDirectory.FindByTelegramUserId(account)!;
        IMiniAppPageProvider provider = Platform.Services.GetServices<IMiniAppPageProvider>().Single(page => page.Route == route);
        MiniAppContext context = new(
            person,
            person.Language,
            new MiniAppQuery(query.ToDictionary(static item => item.Name, static item => item.Value, StringComparer.Ordinal)))
        {
            Bot = Bot,
        };
        return await provider.RenderAsync(context, CancellationToken.None);
    }

    /// <summary>The outbox: what the modules queued for the chats, delivered.</summary>
    public async Task DrainAsync(int passes = 6)
    {
        for (int pass = 0; pass < passes; pass++)
        {
            await Platform.Worker.RunPassAsync(CancellationToken.None);
        }
    }

    /// <summary>The scheduler's due jobs — a submission's reading, a note's recognition — then the outbox.</summary>
    public async Task<int> RunJobsAsync()
    {
        int ran = await Platform.Scheduler.RunDueAsync(CancellationToken.None);
        await DrainAsync();
        return ran;
    }

    /// <summary>One recurring job by its kind, as the scheduler would run it when due.</summary>
    public async Task RunJobAsync(string kind)
    {
        IJobHandler handler = Platform.Services.GetServices<IJobHandler>().Single(candidate => candidate.Kind == kind);
        await handler.RunAsync(JobContext.None, CancellationToken.None);
        await DrainAsync();
    }

    /// <summary>The reminder evaluator's pass at the clock's time, then the outbox.</summary>
    public async Task RemindAsync()
    {
        await Platform.ReminderEvaluator.RunAsync(JobContext.None, CancellationToken.None);
        await DrainAsync();
    }

    public async Task<int> CountAsync(string sql)
    {
        await using NpgsqlConnection connection = await Platform.OpenOwnerAsync();
        await using NpgsqlCommand command = new(sql, connection);
        return (int)(long)(await command.ExecuteScalarAsync())!;
    }

    public async Task<object?> ScalarAsync(string sql)
    {
        await using NpgsqlConnection connection = await Platform.OpenOwnerAsync();
        await using NpgsqlCommand command = new(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await Platform.DisposeAsync();
        if (Directory.Exists(_dataDirectory))
        {
            Directory.Delete(_dataDirectory, recursive: true);
        }
    }

    private Task HandleAsync(IncomingUpdate update) => Platform.Engine.HandleAsync(update, CancellationToken.None);
}
