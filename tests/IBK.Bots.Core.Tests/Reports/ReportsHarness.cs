using System.Globalization;
using System.Net;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Reminders;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Core.Reports;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace IBK.Bots.Core.Tests.Reports;

/// <summary>
/// The reports engine with something to report on (plan/19 §7). It is deliberately built without a module: the three
/// service reports are Core's own, so the wizard, the executor and the two file buttons can all be proved without
/// anything from parts 13–17 being involved — which is also the proof that the engine does not depend on them.
/// <para>
/// The rows the reports read are written straight into <c>core.app_log</c>. That is what the platform writes there
/// anyway; putting them in by hand is how a test decides what a day looked like.
/// </para>
/// </summary>
internal sealed class ReportsHarness : IAsyncDisposable
{
    public const string Bot = "main";

    /// <summary>The administrator: the one role all three service reports are open to.</summary>
    public const long AdminAccount = 500;

    /// <summary>An office worker: one of the three reports is theirs.</summary>
    public const long OfficeAccount = 300;

    /// <summary>A foreman: none of them are.</summary>
    public const long ForemanAccount = 100;

    private ReportsHarness(MasterDataHarness platform) => Platform = platform;

    public MasterDataHarness Platform { get; }

    public UserInfo Admin { get; private set; } = null!;

    public UserInfo Office { get; private set; } = null!;

    public UserInfo Foreman { get; private set; } = null!;

    public IReadOnlyList<ObjectInfo> Sites { get; private set; } = [];

    public ObjectInfo Site => Sites[0];

    public ControllableClock Clock => Platform.Clock!;

    public FakeTelegramTransport Telegram => Platform.Transport!;

    public IReports Reports => Platform.Services.GetRequiredService<IReports>();

    public IReportExecutor Executor => Platform.Services.GetRequiredService<IReportExecutor>();

    public ReportCards Cards => Platform.Services.GetRequiredService<ReportCards>();

    public IReadOnlyList<string> Messages => MessagesTo(AdminAccount);

    public string Last => Messages.Count > 0 ? Messages[^1] : string.Empty;

    /// <summary>The captions of the bottom keyboard the administrator last got.</summary>
    public IReadOnlyList<string> Buttons =>
        [.. Telegram.Sent.LastOrDefault(static message => message.ChatId == AdminAccount && message.Message.ReplyKeyboard is not null)?.Message.ReplyKeyboard!.Rows.SelectMany(static row => row) ?? []];

    /// <summary>
    /// The buttons under the last message that has any. The finished report is not the last message in the chat —
    /// the engine draws the main menu after a flow ends — so "the last message" would be the menu.
    /// </summary>
    public IReadOnlyList<InlineButton> Inline =>
        [.. Telegram.Sent.LastOrDefault(static message => message.ChatId == AdminAccount && message.Message.InlineKeyboard is not null)?.Message.InlineKeyboard!.Rows.SelectMany(static row => row) ?? []];

    /// <summary>Whether anything the administrator was sent contains this text.</summary>
    public bool Said(string text) => Messages.Any(message => message.Contains(text, StringComparison.Ordinal));

    public string Text(string key, params object?[] arguments) => Platform.Texts.Resolve(key, Admin.Language, arguments);

    public static async Task<ReportsHarness> StartAsync(
        string purpose,
        ControllableClock? clock = null,
        Action<IServiceCollection>? services = null)
    {
        MasterDataHarness platform = await MasterDataHarness.CreateAsync(
            purpose,
            clock: clock ?? new ControllableClock(new DateTimeOffset(2026, 9, 21, 9, 0, 0, TimeSpan.Zero)),
            bot: Bot,
            modules: [new ClarifyingModule()],
            services: services);

        ReportsHarness harness = new(platform);
        List<ObjectInfo> sites =
        [
            (await platform.Objects.CreateAsync(new NewObject("SON", "Соняшник"), actorUserId: null)).Value,
            (await platform.Objects.CreateAsync(new NewObject("VOL", "Волошка"), actorUserId: null)).Value,
        ];
        harness.Sites = sites;

        harness.Foreman = (await platform.Users.CreateAsync(
            new NewUser("Петро Прораб", "+380501234567", RoleCodes.Foreman, [.. sites.Select(static site => site.Id)], TelegramUserId: ForemanAccount),
            actorUserId: null)).Value;
        harness.Office = (await platform.Users.CreateAsync(
            new NewUser("Олена ПТО", "+380931234567", RoleCodes.Office, [], TelegramUserId: OfficeAccount),
            actorUserId: null)).Value;
        harness.Admin = (await platform.Users.CreateAsync(
            new NewUser("Ігор Адмін", "+380671234567", RoleCodes.Admin, [], TelegramUserId: AdminAccount),
            actorUserId: null)).Value;

        await platform.ReloadAsync();
        harness.Refresh();
        return harness;
    }

    /// <summary>Opens 📈 Звіти for this person, the way a module's screen does (part 19: <c>StepResult.Start</c>).</summary>
    public async Task<StartOutcome> OpenAsync(long account = AdminAccount)
    {
        UserInfo person = Person(account);
        return await Platform.Engine.StartFlowAsync(
            Bot,
            account,
            person,
            new FlowStart(ReportsFlow.FlowCode),
            replaceDraft: true,
            cancellationToken: CancellationToken.None);
    }

    public Task SendAsync(string text) => SendAsAsync(text, AdminAccount);

    public Task SendAsAsync(string text, long account) =>
        text.StartsWith('/')
            ? HandleAsync(TestUpdates.Command(text[1..], null, account, account, Bot))
            : HandleAsync(TestUpdates.Text(text, account, account, Bot));

    /// <summary>Presses a button by the resource key of its caption, in this person's language.</summary>
    public Task PressAsync(string key, params object?[] arguments) => SendAsync(Platform.Texts.Resolve(key, Admin.Language, arguments));

    public Task<string?> TapAsync(string callbackData) => TapAsAsync(callbackData, AdminAccount);

    public async Task<string?> TapAsAsync(string callbackData, long account)
    {
        IncomingUpdate update = TestUpdates.Callback(callbackData, account, account, Bot);
        CallbackRouter router = Platform.Services.GetRequiredService<CallbackRouter>();
        return router.TryRoute(update, out ICallbackHandler? handler, out CallbackData? data)
            ? await handler!.HandleAsync(data!, update, CancellationToken.None)
            : null;
    }

    /// <summary>One pass of the outbox.</summary>
    public Task DeliverAsync() => Platform.Worker.RunPassAsync(CancellationToken.None);

    public async Task DrainAsync(int passes = 4)
    {
        for (int pass = 0; pass < passes; pass++)
        {
            await DeliverAsync();
        }
    }

    /// <summary>One line in the platform's log — what every module writes and what the service reports count.</summary>
    public async Task<long> LogAsync(
        string moduleCode,
        string eventCode,
        DateOnly day,
        UserInfo? person = null,
        ObjectInfo? site = null,
        int level = 1,
        Guid correlation = default)
    {
        await using NpgsqlConnection connection = await Platform.OpenOwnerAsync();
        await using NpgsqlCommand command = new(
            """
            INSERT INTO core.app_log (at, level, module_code, event_code, message, correlation_id, user_id, object_id, subject_type, subject_id)
            VALUES (@at, @level, @module, @event, @message, @correlation, @user, @object, 'record', 1)
            RETURNING id
            """,
            connection);
        command.Parameters.AddWithValue("at", new DateTimeOffset(day.ToDateTime(new TimeOnly(10, 0)), TimeSpan.FromHours(3)).ToUniversalTime());
        command.Parameters.AddWithValue("level", level);
        command.Parameters.AddWithValue("module", moduleCode);
        command.Parameters.AddWithValue("event", eventCode);
        command.Parameters.AddWithValue("message", "тестовий запис " + eventCode);
        command.Parameters.AddWithValue("correlation", correlation == Guid.Empty ? Guid.NewGuid() : correlation);
        command.Parameters.AddWithValue("user", person is null ? DBNull.Value : person.Id);
        command.Parameters.AddWithValue("object", site is null ? DBNull.Value : site.Id);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>
    /// Runs the newest queued job of this kind with the payload it was queued with — the scheduler's part, without
    /// the scheduler. What a test of a job wants to know is what the job does, not when it is due (part 10).
    /// </summary>
    public async Task RunQueuedAsync(string kind)
    {
        string? payload;
        await using (NpgsqlConnection connection = await Platform.OpenOwnerAsync())
        {
            await using NpgsqlCommand command = new(
                "SELECT payload::text FROM core.scheduled_jobs WHERE kind = @kind ORDER BY id DESC LIMIT 1",
                connection);
            command.Parameters.AddWithValue("kind", kind);
            payload = (await command.ExecuteScalarAsync()) as string;
        }

        Assert.NotNull(payload);
        IJobHandler handler = Platform.Services.GetServices<IJobHandler>().Single(candidate => candidate.Kind == kind);
        await handler.RunAsync(new JobContext(0, payload, Guid.Empty), CancellationToken.None);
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

    public IReadOnlyList<string> MessagesTo(long chatId) =>
        [.. Telegram.Sent.Where(message => message.ChatId == chatId).Select(static message => WebUtility.HtmlDecode(message.Message.Text))];

    public IReadOnlyList<SentDocument> Documents => Telegram.Documents;

    public ValueTask DisposeAsync() => Platform.DisposeAsync();

    /// <summary>The report of this code, as the engine reads it back from the catalogue.</summary>
    public async Task<ReportInfo> ReportAsync(string code) =>
        await Reports.FindAsync(code, CancellationToken.None) ?? throw new InvalidOperationException(code);

    public UserInfo Person(long account) => account switch
    {
        OfficeAccount => Office,
        ForemanAccount => Foreman,
        _ => Admin,
    };

    public static string Day(DateOnly day) => day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    private void Refresh()
    {
        Admin = Platform.UserDirectory.FindById(Admin.Id) ?? Admin;
        Office = Platform.UserDirectory.FindById(Office.Id) ?? Office;
        Foreman = Platform.UserDirectory.FindById(Foreman.Id) ?? Foreman;
    }

    private Task HandleAsync(IncomingUpdate update) => Platform.Engine.HandleAsync(update, CancellationToken.None);
}
