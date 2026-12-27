using System.Globalization;
using System.Net;
using IBK.Bots.Ai.DependencyInjection;
using IBK.Bots.Ai.Runtime;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Core.Files;
using IBK.Bots.Expenses.Application.Abstractions;
using IBK.Bots.Expenses.Application.Prepared;
using IBK.Bots.Expenses.Infrastructure;
using IBK.Bots.Expenses.Infrastructure.Submissions;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace IBK.Bots.Expenses.Tests;

/// <summary>
/// The platform as the Host composes it for this module (plan/13 §7): a migrated database with the <c>expenses</c>
/// schema, one bot on a <see cref="FakeTelegramTransport"/>, the AI module over a <see cref="FakeAiRuntime"/>, files
/// in a temporary directory with a <see cref="FakeDrive"/>, a clock the test moves, and two foremen on one object.
/// The person talks to the bot the way a thumb does — a menu caption, a button, a text, a photo, a press on a card —
/// and the test reads what came back as they would read it.
/// </summary>
internal sealed class ExpensesHarness : IAsyncDisposable
{
    public const string Bot = "main";

    /// <summary>The foreman's Telegram account and, as in every private chat, the chat id.</summary>
    public const long Account = 100;

    /// <summary>A second foreman on the same object — the one whose buttons a forged payload names.</summary>
    public const long OtherAccount = 200;

    /// <summary>A structured answer of the model for a text like «цемент 2 мішки 480, цвяхи 120».</summary>
    public const string TwoItems = """
        {"items":[{"name":"Цемент М500 2 мішки","price":480,"currency":"UAH"},{"name":"Цвяхи","price":120,"currency":"UAH"}],
         "vendor":null,"expense_date":null,"receipt_total":null,"confidence":0.95,"missing_fields":[],
         "clarification_message":null,"clarification_example":null}
        """;

    /// <summary>The model read a receipt: vendor, date and the printed total that matches the items.</summary>
    public const string Receipt = """
        {"items":[{"name":"Фарба біла 10 л","price":3200,"currency":"UAH"},{"name":"Валик","price":305.5,"currency":"UAH"}],
         "vendor":"Епіцентр","expense_date":"2026-09-17","receipt_total":3505.5,"confidence":0.92,"missing_fields":[],
         "clarification_message":null,"clarification_example":null}
        """;

    /// <summary>The model found no price and asks.</summary>
    public const string Question = """
        {"items":[],"vendor":null,"expense_date":null,"receipt_total":null,"confidence":0.3,"missing_fields":["price"],
         "clarification_message":"Скільки коштував цемент?","clarification_example":"цемент 2 мішки 480"}
        """;

    private ExpensesHarness(MasterDataHarness platform, FakeAiRuntime model, FakeDrive drive, string dataDirectory)
    {
        Platform = platform;
        Model = model;
        Drive = drive;
        DataDirectory = dataDirectory;
    }

    public MasterDataHarness Platform { get; }

    public FakeAiRuntime Model { get; }

    public FakeDrive Drive { get; }

    public string DataDirectory { get; }

    public UserInfo Foreman { get; private set; } = null!;

    public UserInfo Other { get; private set; } = null!;

    public ObjectInfo Site { get; private set; } = null!;

    public ControllableClock Clock => Platform.Clock!;

    public FakeTelegramTransport Telegram => Platform.Transport!;

    public ConversationEngine Engine => Platform.Engine;

    public SubmissionService Service => Platform.Services.GetRequiredService<SubmissionService>();

    public ISubmissionStore Submissions => Platform.Services.GetRequiredService<ISubmissionStore>();

    public IRecordStore Records => Platform.Services.GetRequiredService<IRecordStore>();

    public IReceiptIndex Index => Platform.Services.GetRequiredService<IReceiptIndex>();

    /// <summary>Everything the foreman was sent, oldest first, as they read it (the renderer's HTML decoded).</summary>
    public IReadOnlyList<string> Messages => MessagesTo(Account);

    /// <summary>The message on the foreman's screen.</summary>
    public string Last => Messages.Count > 0 ? Messages[^1] : string.Empty;

    /// <summary>The bottom keyboard's captions, flattened.</summary>
    public IReadOnlyList<string> Buttons =>
        [.. Telegram.Sent.LastOrDefault(static message => message.ChatId == Account && message.Message.ReplyKeyboard is not null)?.Message.ReplyKeyboard!.Rows.SelectMany(static row => row) ?? []];

    /// <summary>The buttons under the last message the foreman got, flattened; empty when it carried none.</summary>
    public IReadOnlyList<InlineButton> Inline =>
        [.. Telegram.Sent.LastOrDefault(static message => message.ChatId == Account)?.Message.InlineKeyboard?.Rows.SelectMany(static row => row) ?? []];

    public string Text(string key, params object?[] arguments) => Platform.Texts.Resolve(key, Foreman.Language, arguments);

    public static async Task<ExpensesHarness> StartAsync(string purpose, int sites = 1, ControllableClock? clock = null)
    {
        string dataDirectory = Path.Combine(Path.GetTempPath(), "ibk-expenses-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDirectory);
        FakeAiRuntime model = new();
        FakeDrive drive = new();

        MasterDataHarness platform = await MasterDataHarness.CreateAsync(
            purpose,
            clock: clock ?? new ControllableClock(new DateTimeOffset(2026, 9, 18, 9, 0, 0, TimeSpan.Zero)),
            bot: Bot,
            modules: [new ExpensesModule()],
            services: services => Configure(services, model, drive, dataDirectory));

        ExpensesHarness harness = new(platform, model, drive, dataDirectory);
        List<long> objects = [];
        string[] names = ["Соняшник", "Волошка", "Барвінок"];
        for (int index = 0; index < sites; index++)
        {
            ObjectInfo site = (await platform.Objects.CreateAsync(new NewObject($"S{index.ToString(CultureInfo.InvariantCulture)}", names[index % names.Length]), actorUserId: null)).Value;
            objects.Add(site.Id);
            harness.Site ??= site;
        }

        harness.Foreman = (await platform.Users.CreateAsync(new NewUser("Петро Прораб", "+380501234567", RoleCodes.Foreman, objects, TelegramUserId: Account), actorUserId: null)).Value;
        harness.Other = (await platform.Users.CreateAsync(new NewUser("Іван Інший", "+380671234567", RoleCodes.Foreman, objects, TelegramUserId: OtherAccount), actorUserId: null)).Value;
        await platform.ReloadAsync();
        harness.Refresh();
        return harness;
    }

    /// <summary>What the composition root adds beside the platform and the module; shared with the contract suites.</summary>
    public static void Configure(IServiceCollection services, FakeAiRuntime model, FakeDrive drive, string dataDirectory)
    {
        services.Configure<StorageOptions>(options => options.DataDirectory = dataDirectory);
        services.AddSingleton<IDrive>(drive);
        services.AddSingleton<IAiRuntime>(model);
        services.AddBotsAi();
    }

    /// <summary>The person typed something; a leading slash makes it a command.</summary>
    public Task SendAsync(string text) =>
        text.StartsWith('/')
            ? HandleAsync(TestUpdates.Command(text[1..], null, Account, Account, Bot))
            : HandleAsync(TestUpdates.Text(text, Account, Account, Bot));

    /// <summary>The person sent one photo; <paramref name="uniqueId"/> is what Telegram would call the file everywhere.</summary>
    public Task PhotoAsync(string uniqueId, string? caption = null) =>
        HandleAsync(TestUpdates.Photo(uniqueId, Account, Account, bot: Bot) with { Text = caption });

    /// <summary>Several photos sent together — what the dispatcher's media-group window hands the engine as one update.</summary>
    public Task AlbumAsync(params string[] uniqueIds) =>
        HandleAsync(TestUpdates.Photo(uniqueIds[0], Account, Account, mediaGroupId: "album-1", bot: Bot) with
        {
            Photos = [.. uniqueIds.Select(static id => new IncomingPhoto(id, id, 800, 600, 1024))],
        });

    /// <summary>From wherever the person is to the format step of the record flow: /start, the menu caption (one object skips the picker).</summary>
    public async Task OpenAsync()
    {
        await SendAsync("/start");
        await SendAsync(Text(ExpensesTexts.Menu));
    }

    /// <summary>✍️ Текст and the words — the whole of handing an expense in.</summary>
    public async Task TextAsync(string text)
    {
        await OpenAsync();
        await SendAsync(Text("expenses.kind.text"));
        await SendAsync(text);
    }

    /// <summary>📷 Фото and the photo.</summary>
    public async Task ReceiptAsync(string uniqueId, string? caption = null)
    {
        await OpenAsync();
        await SendAsync(Text("expenses.kind.photo"));
        await PhotoAsync(uniqueId, caption);
    }

    /// <summary>An inline button press by the foreman, routed by its prefix exactly as the dispatcher routes one. Returns the toast.</summary>
    public Task<string?> TapAsync(string callbackData) => TapAsAsync(callbackData, Account);

    /// <summary>The same press from another account — a payload somebody forwarded or forged.</summary>
    public async Task<string?> TapAsAsync(string callbackData, long account)
    {
        IncomingUpdate update = TestUpdates.Callback(callbackData, account, account, Bot);
        CallbackRouter router = Platform.Services.GetRequiredService<CallbackRouter>();
        return router.TryRoute(update, out ICallbackHandler? handler, out CallbackData? data)
            ? await handler!.HandleAsync(data!, update, CancellationToken.None)
            : null;
    }

    /// <summary>Presses the button under the last card whose caption is the given text key.</summary>
    public Task<string?> PressAsync(string captionKey, params object?[] arguments)
    {
        string caption = Text(captionKey, arguments);
        InlineButton button = Inline.FirstOrDefault(candidate => candidate.Caption == caption)
            ?? throw new InvalidOperationException($"No button «{caption}» under the last card; the buttons are: {string.Join(" | ", Inline.Select(static candidate => candidate.Caption))}");
        return TapAsync(button.CallbackData);
    }

    /// <summary>The scheduler's pass over the due jobs (the submission job among them), then the outbox's.</summary>
    public async Task<int> RunJobsAsync()
    {
        int ran = await Platform.Scheduler.RunDueAsync(CancellationToken.None);
        await Platform.Worker.RunPassAsync(CancellationToken.None);
        return ran;
    }

    /// <summary>The newest submission row, as the store reads it.</summary>
    public async Task<Submission> LastSubmissionAsync()
    {
        await using NpgsqlConnection connection = await Platform.OpenOwnerAsync();
        await using NpgsqlCommand command = new("SELECT max(id) FROM expenses.submissions", connection);
        object? id = await command.ExecuteScalarAsync();
        Assert.True(id is long, "no submission was created");
        return (await Submissions.FindAsync((long)id!))!;
    }

    public async Task<int> CountAsync(string sql)
    {
        await using NpgsqlConnection connection = await Platform.OpenOwnerAsync();
        await using NpgsqlCommand command = new(sql, connection);
        return (int)(long)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>A prepared submission of one person, already on their card, the way the job leaves it (for tests that start there).</summary>
    public async Task<Submission> PreparedAsync(UserInfo person, PreparedSubmission prepared, string kind = "text", string? uniqueId = null)
    {
        int messageId = Random.Shared.Next(100_000, 1_000_000);
        (Submission submission, _) = await Submissions.CreateAsync(
            new NewSubmission(Platform.Bots.Require(Bot), person.TelegramUserId!.Value, messageId, person.Id, Site.Id, kind, kind == "text" ? "тест" : null, uniqueId is null ? null : "BAAC" + uniqueId, uniqueId, Guid.CreateVersion7()),
            Clock.UtcNow);
        await Submissions.SavePreparedAsync(submission.Id, prepared, null, null, "needs_confirmation");
        return (await Submissions.FindAsync(submission.Id))!;
    }

    /// <summary>A written submission of one person: the records are in, the receipt indexed, the cancel window open.</summary>
    public async Task<(Submission Submission, IReadOnlyList<ExpenseRecord> Records)> WrittenAsync(UserInfo person, PreparedSubmission prepared, string kind = "text", string? uniqueId = null)
    {
        Submission submission = await PreparedAsync(person, prepared, kind, uniqueId);
        IReadOnlyList<ExpenseRecord> records = await Records.WriteAsync(submission, prepared, Clock.UtcNow);
        return ((await Submissions.FindAsync(submission.Id))!, records);
    }

    /// <summary>The process died and came back; Telegram, the model and the clock did not.</summary>
    public async Task RestartAsync()
    {
        await Platform.RestartAsync();
        Refresh();
    }

    public async Task ReloadAsync()
    {
        await Platform.ReloadAsync();
        Refresh();
    }

    public IReadOnlyList<string> MessagesTo(long chatId) =>
        [.. Telegram.Sent.Where(message => message.ChatId == chatId).Select(static message => WebUtility.HtmlDecode(message.Message.Text))];

    public async ValueTask DisposeAsync()
    {
        await Platform.DisposeAsync();
        try
        {
            Directory.Delete(DataDirectory, recursive: true);
        }
        catch (IOException)
        {
            // Left for the OS; a file still open on Windows.
        }
    }

    private Task HandleAsync(IncomingUpdate update) => Engine.HandleAsync(update, CancellationToken.None);

    private void Refresh()
    {
        Foreman = Platform.UserDirectory.FindById(Foreman.Id) ?? Foreman;
        Other = Platform.UserDirectory.FindById(Other.Id) ?? Other;
    }
}
