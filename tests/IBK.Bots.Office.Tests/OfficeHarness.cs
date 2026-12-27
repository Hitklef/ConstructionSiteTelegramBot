using System.Globalization;
using System.Net;
using IBK.Bots.Ai.DependencyInjection;
using IBK.Bots.Ai.Runtime;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Reminders;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Core.Files;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Modules;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure;
using IBK.Bots.Materials.Infrastructure.Flows;
using IBK.Bots.Office.Infrastructure;
using IBK.Bots.Reporting;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace IBK.Bots.Office.Tests;

/// <summary>
/// The office module with something to look at (plan/17 §7). It is registered together with the materials module,
/// because a viewer with nothing to view proves nothing: every decision in the queue is a real approval a real
/// module asked for, every card is drawn by that module's handler, and every operation on the sub-menu is one the
/// registry found. The office user is the person under test; a foreman is here to be refused.
/// </summary>
internal sealed class OfficeHarness : IAsyncDisposable
{
    public const string Bot = "main";

    /// <summary>The office user's Telegram account and chat.</summary>
    public const long Account = 300;

    /// <summary>A foreman — the one who must never see 📥 and whose presses must do nothing.</summary>
    public const long ForemanAccount = 100;

    /// <summary>A second office user, for "уже вирішено".</summary>
    public const long SecondAccount = 400;

    private readonly string _dataDirectory;

    private OfficeHarness(MasterDataHarness platform, string dataDirectory)
    {
        Platform = platform;
        _dataDirectory = dataDirectory;
    }

    public MasterDataHarness Platform { get; }

    public UserInfo Office { get; private set; } = null!;

    public UserInfo Second { get; private set; } = null!;

    public UserInfo Foreman { get; private set; } = null!;

    public ObjectInfo Site { get; private set; } = null!;

    public ControllableClock Clock => Platform.Clock!;

    public FakeTelegramTransport Telegram => Platform.Transport!;

    public IApprovals Approvals => Platform.Services.GetRequiredService<IApprovals>();

    public IRequestStore Requests => Platform.Services.GetRequiredService<IRequestStore>();

    public IResourceStore Resources => Platform.Services.GetRequiredService<IResourceStore>();

    public RequestService Materials => Platform.Services.GetRequiredService<RequestService>();

    /// <summary>Everything the office user was sent, oldest first, decoded the way they read it.</summary>
    public IReadOnlyList<string> Messages => MessagesTo(Account);

    public string Last => Messages.Count > 0 ? Messages[^1] : string.Empty;

    /// <summary>The captions of the bottom keyboard the office user last got.</summary>
    public IReadOnlyList<string> Buttons =>
        [.. Telegram.Sent.LastOrDefault(static message => message.ChatId == Account && message.Message.ReplyKeyboard is not null)?.Message.ReplyKeyboard!.Rows.SelectMany(static row => row) ?? []];

    /// <summary>The buttons under the last message the office user got.</summary>
    public IReadOnlyList<InlineButton> Inline =>
        [.. Telegram.Sent.LastOrDefault(static message => message.ChatId == Account)?.Message.InlineKeyboard?.Rows.SelectMany(static row => row) ?? []];

    public string Text(string key, params object?[] arguments) => Platform.Texts.Resolve(key, Office.Language, arguments);

    /// <summary>Today in Kyiv, as the module reckons it.</summary>
    public DateOnly Today => Formats.Today(Clock);

    /// <summary>«Коли привезли?» of the manual delivery, answered with the day: «Сьогодні (dd.MM)» by default.</summary>
    public Task ArrivedAsync(DateOnly? day = null) =>
        day is { } other && other != Today
            ? SendAsync(other == Today.AddDays(-1) ? Text("materials.manual.date.yesterday", Formats.Day(other)) : Formats.Day(other))
            : SendAsync(Text("materials.manual.date.today", Formats.Day(Today)));

    /// <summary>The Mini App address of a bottom-keyboard button of the office user's last keyboard, ticket and all; null for a plain button.</summary>
    public string? WebAppOf(string caption) =>
        Telegram.Sent
            .LastOrDefault(static message => message.ChatId == Account && message.Message.ReplyKeyboard is not null)
            ?.Message.ReplyKeyboard!.WebApps.GetValueOrDefault(caption);

    public static async Task<OfficeHarness> StartAsync(string purpose, ControllableClock? clock = null, Action<IServiceCollection>? configure = null)
    {
        string dataDirectory = Path.Combine(Path.GetTempPath(), "ibk-office-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDirectory);

        MasterDataHarness platform = await MasterDataHarness.CreateAsync(
            purpose,
            clock: clock ?? new ControllableClock(new DateTimeOffset(2026, 9, 21, 6, 0, 0, TimeSpan.Zero)),
            bot: Bot,
            modules: [new MaterialsModule(), new OfficeModule()],
            services: services =>
            {
                Configure(services, new FakeAiRuntime(), dataDirectory);
                configure?.Invoke(services);
            });

        OfficeHarness harness = new(platform, dataDirectory);
        ObjectInfo site = (await platform.Objects.CreateAsync(new NewObject("SON", "Соняшник"), actorUserId: null)).Value;
        harness.Site = site;
        harness.Foreman = (await platform.Users.CreateAsync(new NewUser("Петро Прораб", "+380501234567", RoleCodes.Foreman, [site.Id], TelegramUserId: ForemanAccount), actorUserId: null)).Value;
        harness.Office = (await platform.Users.CreateAsync(new NewUser("Олена ПТО", "+380931234567", RoleCodes.Office, [site.Id], TelegramUserId: Account), actorUserId: null)).Value;
        harness.Second = (await platform.Users.CreateAsync(new NewUser("Ігор ПТО", "+380671234567", RoleCodes.Office, [site.Id], TelegramUserId: SecondAccount), actorUserId: null)).Value;
        await platform.ReloadAsync();
        harness.Refresh();
        return harness;
    }

    /// <summary>What the composition root adds beside the platform and the modules; shared with the contract suites.</summary>
    public static void Configure(IServiceCollection services, FakeAiRuntime model, string dataDirectory)
    {
        services.Configure<StorageOptions>(options => options.DataDirectory = dataDirectory);
        services.AddSingleton<IDrive>(_ => new FakeDrive());
        services.AddSingleton<IAiRuntime>(model);
        services.AddBotsAi();
        services.AddBotsReporting();
    }

    /// <summary>The office user typed something; a leading slash makes it a command.</summary>
    public Task SendAsync(string text) => SendAsAsync(text, Account);

    public Task SendAsAsync(string text, long account) =>
        text.StartsWith('/')
            ? HandleAsync(TestUpdates.Command(text[1..], null, account, account, Bot))
            : HandleAsync(TestUpdates.Text(text, account, account, Bot));

    /// <summary>From wherever the person is to «📥 Перевірка».</summary>
    public async Task OpenAsync(long account = Account)
    {
        await SendAsAsync("/start", account);
        await SendAsAsync(Platform.Texts.Resolve(OfficeTexts.Menu, Office.Language), account);
    }

    /// <summary>📥 → 📥 Черга: the queue itself.</summary>
    public async Task QueueAsync()
    {
        await OpenAsync();
        await SendAsync(Text("office.menu.queue"));
    }

    /// <summary>
    /// An operation started as its flow, the way ⚙️ Адмін starts one for an administrator: the operations that left
    /// the estimator's menu on 2026-10-13 (manual delivery, closing a request, the request limit) are the
    /// administrator's now, and this harness has no admin module to press them in.
    /// </summary>
    public async Task StartOperationAsync(string flowCode, long account = Account)
    {
        // An administrator's operation (since 2026-10-13: manual delivery, closing a request, the limit) is started by the
        // estimator who is also the administrator — the owner's own arrangement — so the role is granted here first.
        UserInfo person = Platform.UserDirectory.FindByTelegramUserId(account)!;
        ModuleOperationsRegistry operations = Platform.Services.GetRequiredService<ModuleOperationsRegistry>();
        if (operations.All.FirstOrDefault(operation => operation.Flow.Code == flowCode) is { } operation && !ModuleOperationsRegistry.Allows(operation, person))
        {
            Assert.True((await Platform.Users.SetRolesAsync(person.Id, [.. person.Roles, RoleCodes.Admin], actorUserId: null)).IsSuccess);
            await Platform.ReloadAsync();
            person = Platform.UserDirectory.FindByTelegramUserId(account)!;
        }

        StartOutcome outcome = await Platform.Engine.StartFlowAsync(Bot, account, person, new FlowStart(flowCode), replaceDraft: true);
        Assert.Equal(StartOutcome.Started, outcome);
    }

    /// <summary>A request of the foreman's, waiting for the office — something for the queue to hold.</summary>
    public async Task<Request> RequestAsync(params (string Name, string Unit, decimal Qty)[] items)
    {
        ArgumentNullException.ThrowIfNull(items);

        Request request = await Requests.CreateAsync(
            new NewRequest(
                Site.Id,
                Foreman.Id,
                string.Join(", ", items.Select(static item => item.Name)),
                [.. items.Select(item => new NewRequestItem(null, null, item.Name, item.Unit, item.Qty, true, false))]),
            PublicId.Of(Site.Code, await NextAsync()),
            Clock.UtcNow);

        await Approvals.RequestAsync(
            new ApprovalRequest(
                ModuleCodes.Materials,
                ApprovalKinds.RequestApproval,
                "request",
                request.Id,
                Foreman.Id,
                RoleCodes.Office,
                Site.Id));
        return request;
    }

    /// <summary>An inline button press, routed by its prefix exactly as the dispatcher routes one.</summary>
    public Task<string?> TapAsync(string callbackData) => TapAsAsync(callbackData, Account);

    public async Task<string?> TapAsAsync(string callbackData, long account)
    {
        IncomingUpdate update = TestUpdates.Callback(callbackData, account, account, Bot);
        CallbackRouter router = Platform.Services.GetRequiredService<CallbackRouter>();
        return router.TryRoute(update, out ICallbackHandler? handler, out CallbackData? data)
            ? await handler!.HandleAsync(data!, update, CancellationToken.None)
            : null;
    }

    /// <summary>One pass of the outbox: whatever was queued is delivered.</summary>
    public Task DeliverAsync() => Platform.Worker.RunPassAsync(CancellationToken.None);

    /// <summary>
    /// The outbox until it is empty. One pass claims one row per chat — that is how the platform keeps to
    /// Telegram's one message per second — so a test that queued several things for one person needs several.
    /// </summary>
    public async Task DrainAsync(int passes = 6)
    {
        for (int pass = 0; pass < passes; pass++)
        {
            await DeliverAsync();
        }
    }

    /// <summary>
    /// Runs one of the module's job handlers by its kind, the way the scheduler would. The harness does not seed
    /// <c>core.scheduled_jobs</c>, and when a job is due is the platform's business (part 10) and the startup
    /// check's; what a test of this module wants to know is what the job does when it runs.
    /// </summary>
    public Task RunJobAsync(string kind)
    {
        IJobHandler handler = Platform.Services.GetServices<IJobHandler>().Single(candidate => candidate.Kind == kind);
        return handler.RunAsync(JobContext.None, CancellationToken.None);
    }

    public IReadOnlyList<string> MessagesTo(long chatId) =>
        [.. Telegram.Sent.Where(message => message.ChatId == chatId).Select(static message => WebUtility.HtmlDecode(message.Message.Text))];

    public IReadOnlyList<InlineButton> InlineTo(long chatId) =>
        [.. Telegram.Sent.LastOrDefault(message => message.ChatId == chatId)?.Message.InlineKeyboard?.Rows.SelectMany(static row => row) ?? []];

    public async Task<int> CountAsync(string sql)
    {
        await using NpgsqlConnection connection = await Platform.OpenOwnerAsync();
        await using NpgsqlCommand command = new(sql, connection);
        return (int)(long)(await command.ExecuteScalarAsync())!;
    }

    public async Task ReloadAsync()
    {
        await Platform.ReloadAsync();
        Refresh();
    }

    public async ValueTask DisposeAsync()
    {
        await Platform.DisposeAsync();
        if (Directory.Exists(_dataDirectory))
        {
            Directory.Delete(_dataDirectory, recursive: true);
        }
    }

    private async Task<long> NextAsync()
    {
        ICounters counters = Platform.Services.GetRequiredService<ICounters>();
        return await counters.NextAsync("materials.request." + Site.Id.ToString(CultureInfo.InvariantCulture));
    }

    private void Refresh()
    {
        Office = Platform.UserDirectory.FindById(Office.Id) ?? Office;
        Second = Platform.UserDirectory.FindById(Second.Id) ?? Second;
        Foreman = Platform.UserDirectory.FindById(Foreman.Id) ?? Foreman;
    }

    private Task HandleAsync(IncomingUpdate update) => Platform.Engine.HandleAsync(update, CancellationToken.None);
}
