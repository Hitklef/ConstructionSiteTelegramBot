using System.Globalization;
using System.Net;
using IBK.Bots.Ai.DependencyInjection;
using IBK.Bots.Ai.Runtime;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Reminders;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Core.Files;
using IBK.Bots.Core.Localization;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure;
using IBK.Bots.Materials.Infrastructure.Deliveries;
using IBK.Bots.Materials.Infrastructure.Flows;
using IBK.Bots.Reporting;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace IBK.Bots.Materials.Tests;

/// <summary>
/// The platform as the Host composes it for this module (plan/15 §7): a migrated database with the
/// <c>materials</c> schema, one bot on a <see cref="FakeTelegramTransport"/>, a clock the test moves, a foreman with
/// his objects and an office user who decides. The person talks to the bot the way a thumb does and the test reads
/// what came back as they would read it.
/// </summary>
internal sealed class MaterialsHarness : IAsyncDisposable
{
    public const string Bot = "main";

    /// <summary>The foreman's Telegram account and, as in every private chat, the chat id.</summary>
    public const long Account = 100;

    /// <summary>A second foreman on the same first object — the one whose request a forged payload names.</summary>
    public const long OtherAccount = 200;

    /// <summary>The office user who approves and rejects.</summary>
    public const long OfficeAccount = 300;

    private readonly string _dataDirectory;

    private MaterialsHarness(MasterDataHarness platform, FakeAiRuntime model, FakeInvoiceRecognition reader, string dataDirectory)
    {
        Platform = platform;
        Model = model;
        Reader = reader;
        _dataDirectory = dataDirectory;
    }

    public MasterDataHarness Platform { get; }

    /// <summary>The model behind <c>materials.match_shortlist</c>; a test arranges its answer or makes it fail.</summary>
    public FakeAiRuntime Model { get; }

    /// <summary>What a photograph "says": the seam plan/16 §4 puts between the pipeline and everything downstream.</summary>
    public FakeInvoiceRecognition Reader { get; }

    public UserInfo Foreman { get; private set; } = null!;

    public UserInfo Other { get; private set; } = null!;

    public UserInfo Office { get; private set; } = null!;

    public IReadOnlyList<ObjectInfo> Sites { get; private set; } = [];

    public ObjectInfo Site => Sites[0];

    public ControllableClock Clock => Platform.Clock!;

    public FakeTelegramTransport Telegram => Platform.Transport!;

    public RequestService Service => Platform.Services.GetRequiredService<RequestService>();

    public IRequestStore Requests => Platform.Services.GetRequiredService<IRequestStore>();

    public IResourceStore Resources => Platform.Services.GetRequiredService<IResourceStore>();

    public DeliveryService Deliveries => Platform.Services.GetRequiredService<DeliveryService>();

    public IDeliveryStore DeliveryStore => Platform.Services.GetRequiredService<IDeliveryStore>();

    public IMatchingMemory Memory => Platform.Services.GetRequiredService<IMatchingMemory>();

    public IApprovals Approvals => Platform.Services.GetRequiredService<IApprovals>();

    /// <summary>Everything the foreman was sent, oldest first, as they read it (the renderer's HTML decoded).</summary>
    public IReadOnlyList<string> Messages => MessagesTo(Account);

    public string Last => Messages.Count > 0 ? Messages[^1] : string.Empty;

    /// <summary>The last message that is not the main menu — what the person is actually reading (part 14's lesson).</summary>
    public string Card => LastCard is { } card ? WebUtility.HtmlDecode(card.Message.Text) : string.Empty;

    public IReadOnlyList<InlineButton> Inline =>
        [.. LastCard?.Message.InlineKeyboard?.Rows.SelectMany(static row => row) ?? []];

    /// <summary>The captions of the bottom keyboard the foreman last got.</summary>
    public IReadOnlyList<string> Buttons =>
        [.. Telegram.Sent.LastOrDefault(static message => message.ChatId == Account && message.Message.ReplyKeyboard is not null)?.Message.ReplyKeyboard!.Rows.SelectMany(static row => row) ?? []];

    public string Text(string key, params object?[] arguments) => Platform.Texts.Resolve(key, Foreman.Language, arguments);

    /// <param name="purpose">Names the test database.</param>
    /// <param name="sites">How many objects the foremen share; one means the picker skips itself.</param>
    /// <param name="clock">A clock of the test's own; the default is a Monday morning in September 2026.</param>
    /// <param name="configure">What a test adds to the container — the Mini App's address, to run with the app published.</param>
    public static async Task<MaterialsHarness> StartAsync(string purpose, int sites = 1, ControllableClock? clock = null, Action<IServiceCollection>? configure = null)
    {
        string dataDirectory = Path.Combine(Path.GetTempPath(), "ibk-materials-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDirectory);
        FakeAiRuntime model = new();
        FakeInvoiceRecognition reader = new();

        MasterDataHarness platform = await MasterDataHarness.CreateAsync(
            purpose,
            clock: clock ?? new ControllableClock(new DateTimeOffset(2026, 9, 21, 6, 0, 0, TimeSpan.Zero)),
            bot: Bot,
            modules: [new MaterialsModule()],
            services: services =>
            {
                Configure(services, model, reader, dataDirectory);
                configure?.Invoke(services);
            });

        MaterialsHarness harness = new(platform, model, reader, dataDirectory);
        List<ObjectInfo> objects = [];
        (string Code, string Name)[] names = [("SON", "Соняшник"), ("VOL", "Волошка"), ("BAR", "Барвінок")];
        for (int index = 0; index < sites; index++)
        {
            (string code, string name) = names[index % names.Length];
            objects.Add((await platform.Objects.CreateAsync(new NewObject(code, name), actorUserId: null)).Value);
        }

        IReadOnlyList<long> ids = [.. objects.Select(static site => site.Id)];
        harness.Sites = objects;
        harness.Foreman = (await platform.Users.CreateAsync(new NewUser("Петро Прораб", "+380501234567", RoleCodes.Foreman, ids, TelegramUserId: Account), actorUserId: null)).Value;
        harness.Other = (await platform.Users.CreateAsync(new NewUser("Іван Інший", "+380671234567", RoleCodes.Foreman, [objects[0].Id], TelegramUserId: OtherAccount), actorUserId: null)).Value;
        harness.Office = (await platform.Users.CreateAsync(new NewUser("Олена ПТО", "+380931234567", RoleCodes.Office, ids, TelegramUserId: OfficeAccount), actorUserId: null)).Value;
        await platform.ReloadAsync();
        harness.Refresh();
        return harness;
    }

    /// <summary>What the composition root adds beside the platform and the module; shared with the contract suites.</summary>
    public static void Configure(IServiceCollection services, FakeAiRuntime model, FakeInvoiceRecognition reader, string dataDirectory)
    {
        services.Configure<StorageOptions>(options => options.DataDirectory = dataDirectory);
        services.AddSingleton<IDrive>(_ => new FakeDrive());
        services.AddSingleton<IAiRuntime>(model);
        services.AddSingleton<IInvoiceRecognition>(reader);
        services.AddBotsAi();
        services.AddBotsReporting();
    }

    /// <summary>The person typed something; a leading slash makes it a command.</summary>
    public Task SendAsync(string text) =>
        text.StartsWith('/')
            ? HandleAsync(TestUpdates.Command(text[1..], null, Account, Account, Bot))
            : HandleAsync(TestUpdates.Text(text, Account, Account, Bot));

    /// <summary>The same, typed by another foreman from his own chat.</summary>
    public Task SendAsAsync(string text, long account) =>
        text.StartsWith('/')
            ? HandleAsync(TestUpdates.Command(text[1..], null, account, account, Bot))
            : HandleAsync(TestUpdates.Text(text, account, account, Bot));

    /// <summary>
    /// A request of the other foreman's on the one site, approved and ordered — the older order a later document is
    /// counted against first (FIFO, plan/16 §4).
    /// </summary>
    public async Task<Request> OrderedByOtherAsync(string items)
    {
        await SendAsAsync("/start", OtherAccount);
        await SendAsAsync(Platform.Texts.Resolve(MaterialsTexts.Menu, Other.Language), OtherAccount);
        await SendAsAsync(Platform.Texts.Resolve("materials.action.new", Other.Language), OtherAccount);
        await SendAsAsync(items, OtherAccount);
        await SendAsAsync(Platform.Texts.Resolve("confirm.yes", Other.Language), OtherAccount);

        return await ApproveAndOrderAsync();
    }

    /// <summary>
    /// The office's decision on the newest pending request: every line approved and ordered, as the decision flow
    /// writes it (plan/15 §10, <see cref="RequestDecisionFlow.OrderedChange"/>).
    /// </summary>
    private async Task<Request> ApproveAndOrderAsync()
    {
        Approval approval = (await Approvals.PendingForRoleAsync(RoleCodes.Office))[^1];
        Request request = (await Service.FindAsync(approval.SubjectId, CancellationToken.None))!;
        Dictionary<string, string> ordered = new(StringComparer.Ordinal) { [RequestDecisionFlow.OrderedChange] = "1" };
        ApprovalDecision decision = new(
            ItemVerdicts.Approve,
            null,
            [.. request.Items.Select(item => new ItemVerdict(item.Id, ItemVerdicts.Approve, null, ordered))]);
        Result<Approval> decided = await Approvals.DecideAsync(approval.Id, decision, Office.Id);
        if (!decided.IsSuccess)
        {
            throw new InvalidOperationException($"the office could not approve {request.PublicId}: {decided.Error}");
        }

        return (await Service.FindAsync(request.Id, CancellationToken.None))!;
    }

    /// <summary>From wherever the person is to the first screen of the materials flow.</summary>
    public async Task OpenAsync()
    {
        await SendAsync("/start");
        await SendAsync(Text(MaterialsTexts.Menu));
    }

    /// <summary>
    /// An operation started as its flow for <paramref name="account"/>, the way the office's and the administrator's
    /// menus start one (plan/17 §4): this harness has neither module, and an operation is its flow.
    /// </summary>
    public async Task StartOperationAsync(string flowCode, long account = OfficeAccount)
    {
        UserInfo person = Platform.UserDirectory.FindByTelegramUserId(account)!;
        StartOutcome outcome = await Platform.Engine.StartFlowAsync(Bot, account, person, new FlowStart(flowCode), replaceDraft: true);
        Assert.Equal(StartOutcome.Started, outcome);
    }

    /// <summary>A workbook with these rows, sent as a document by <paramref name="account"/> — the estimate, or an act's sheet.</summary>
    public Task DocumentAsync(IReadOnlyList<IReadOnlyList<string>> rows, long account = OfficeAccount)
    {
        string path = TestWorkbook.Save(rows, _dataDirectory);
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

    /// <summary>
    /// 📦 → (object) → ➕ Нова заявка → the items: the whole of asking for materials. Where the Mini App is published
    /// the step takes the list and not a message (plan/15 §16), so the same text is sent the way the list sends it —
    /// the sheet's positions by id, the rest as written lines — and a test reads the same whichever way the app is.
    /// </summary>
    public async Task RequestAsync(string items, string? site = null)
    {
        await OpenAsync();
        if (Sites.Count > 1)
        {
            await SendAsync(Buttons.First(caption => caption.Contains(site ?? Site.Name, StringComparison.Ordinal)));
        }

        await SendAsync(Text("materials.action.new"));
        if (!Platform.Services.GetRequiredService<IMiniAppLinks>().IsPublished)
        {
            await SendAsync(items);
            return;
        }

        long objectId = site is null ? Site.Id : Sites.First(candidate => candidate.Name.Contains(site, StringComparison.Ordinal)).Id;
        IReadOnlyList<RequestLine> parsed = RequestText.Parse(items);
        IReadOnlyDictionary<string, ResourceItem> positions = await Resources.FindAsync(objectId, [.. parsed.Where(static line => line.Kind == RequestLineKind.Numbered).Select(static line => line.PosNo!)]);
        string sheet = string.Join(';', parsed
            .Where(line => line.Kind == RequestLineKind.Numbered && positions.ContainsKey(line.PosNo!))
            .Select(line => positions[line.PosNo!].Id.ToString(CultureInfo.InvariantCulture) + ":" + line.Qty.ToString(CultureInfo.InvariantCulture)));
        string off = string.Join('\n', parsed.Where(static line => line.Kind == RequestLineKind.Written).Select(static line => line.Text));
        await SendFormAsAsync(Account, "mt_request_pick", new { sheet, off });
    }

    /// <summary>📦 → (object) → 📄 Накладна: as far as the request picker, which is where the two paths part.</summary>
    public async Task InvoiceAsync(string? site = null)
    {
        await OpenAsync();
        if (Sites.Count > 1)
        {
            await SendAsync(Buttons.First(caption => caption.Contains(site ?? Site.Name, StringComparison.Ordinal)));
        }

        await SendAsync(Text("materials.action.invoice"));
    }

    /// <summary>The foreman sent one photograph; the fake transport serves a file for it so the platform can store it.</summary>
    public Task PhotoAsync(string uniqueId, string? caption = null)
    {
        Telegram.Serve(uniqueId, PageAsync(uniqueId));
        return HandleAsync(TestUpdates.Photo(uniqueId, Account, Account, bot: Bot) with { Text = caption });
    }

    /// <summary>A file on disk that stands in for a photographed page; its content never matters, only that it exists.</summary>
    public string PageAsync(string uniqueId)
    {
        string path = Path.Combine(_dataDirectory, uniqueId + ".jpg");
        if (!File.Exists(path))
        {
            File.WriteAllBytes(path, [0xFF, 0xD8, 0xFF, 0xDB, 0x00, 0x01, 0xFF, 0xD9]);
        }

        return path;
    }

    /// <summary>
    /// The whole of handing in a photographed delivery note: 📄 Накладна, the request (or «📦 Без заявки»), the
    /// photographs, «✅ Надіслати», and the reading job — leaving the document with the estimator (plan/16 §10: the
    /// foreman no longer checks what was read).
    /// </summary>
    public async Task DeliverNoteAsync(string uniqueId, string? requestPublicId = null, string? site = null, params string[] morePages)
    {
        ArgumentNullException.ThrowIfNull(morePages);

        await InvoiceAsync(site);
        await SendAsync(requestPublicId is { Length: > 0 } number
            ? Buttons.First(caption => caption.Contains(number, StringComparison.Ordinal))
            : Text("materials.invoice.request.none"));
        if (Platform.Services.GetRequiredService<IMiniAppLinks>().IsPublished)
        {
            // With the app the chat asks how (plan/16 §11): the photograph.
            await SendAsync(Text("materials.invoice.way.photo"));
        }

        await PhotoAsync(uniqueId);
        foreach (string page in morePages)
        {
            await PhotoAsync(page);
        }

        await SendPhotosAsync(1 + morePages.Length);
        await ReadAsync();
    }

    /// <summary>«✅ Надіслати (n)» under the photographs.</summary>
    public Task SendPhotosAsync(int pages) =>
        SendAsync(Text("materials.invoice.photo.send", pages.ToString(CultureInfo.InvariantCulture)));

    /// <summary>
    /// Runs the queued <c>materials.recognize_invoice</c> job the way the scheduler would, and delivers what it queued —
    /// the foreman's redrawn acknowledgement and the estimator's card, which are two chats' worth of passes.
    /// </summary>
    public async Task ReadAsync()
    {
        await Platform.Scheduler.RunDueAsync(CancellationToken.None);
        await DrainAsync();
    }

    /// <summary>
    /// The last message the foreman got that mentions <paramref name="fragment"/> — a document number, most often.
    /// The outbox delivers status events after the card that prompted them, so «the last message» is not the card.
    /// </summary>
    public string CardAbout(string fragment) =>
        Messages.LastOrDefault(message => message.Contains(fragment, StringComparison.Ordinal))
        ?? throw new InvalidOperationException($"Nothing the foreman got mentions «{fragment}»; he got: {string.Join(" | ", Messages)}");

    /// <summary>The buttons under the last message that mentions <paramref name="fragment"/>.</summary>
    public IReadOnlyList<InlineButton> InlineAbout(string fragment) =>
        [.. Telegram.Sent
            .LastOrDefault(message => message.ChatId == Account
                && WebUtility.HtmlDecode(message.Message.Text).Contains(fragment, StringComparison.Ordinal))
            ?.Message.InlineKeyboard?.Rows.SelectMany(static row => row) ?? []];

    /// <summary>
    /// The last message the estimator got that mentions <paramref name="fragment"/> — the card of a delivery, since the
    /// foreman no longer checks what was read (plan/16 §10).
    /// </summary>
    public string OfficeCardAbout(string fragment) =>
        MessagesTo(OfficeAccount).LastOrDefault(message => message.Contains(fragment, StringComparison.Ordinal))
        ?? throw new InvalidOperationException($"Nothing the estimator got mentions «{fragment}»; he got: {string.Join(" | ", MessagesTo(OfficeAccount))}");

    /// <summary>The buttons under the last message to the estimator that mentions <paramref name="fragment"/>.</summary>
    public IReadOnlyList<InlineButton> OfficeInlineAbout(string fragment) =>
        [.. Telegram.Sent
            .LastOrDefault(message => message.ChatId == OfficeAccount
                && WebUtility.HtmlDecode(message.Message.Text).Contains(fragment, StringComparison.Ordinal))
            ?.Message.InlineKeyboard?.Rows.SelectMany(static row => row) ?? []];

    /// <summary>A Mini App form answered into <paramref name="account"/>'s chat, as the page sends it.</summary>
    public Task SendFormAsAsync(long account, string form, object values) =>
        HandleAsync(TestUpdates.WebAppData(
            System.Text.Json.JsonSerializer.Serialize(new { form, values }),
            "form",
            account,
            account,
            Bot));

    /// <summary>Today in Kyiv, as the module reckons it.</summary>
    public DateOnly Today => Formats.Today(Clock);

    /// <summary>
    /// A request of the foreman's, approved and marked ordered — the state a delivery can arrive against. Most of
    /// part 16's tests start here, because a delivery note without an order is a different test.
    /// </summary>
    public async Task<Request> OrderedAsync(string items, string? site = null)
    {
        await RequestAsync(items, site);
        await SendAsync(Text("confirm.yes"));
        return await ApproveAndOrderAsync();
    }

    /// <summary>How much of one request line the ledger says has arrived — the one number this module exists for.</summary>
    public async Task<decimal> DeliveredAsync(long requestItemId) =>
        (decimal)(await ScalarAsync($"SELECT qty_delivered FROM materials.v_request_items WHERE id = {requestItemId.ToString(CultureInfo.InvariantCulture)}"))!;

    /// <summary>The office approves whatever is waiting for it, and the outbox runs.</summary>
    public async Task ApproveAsync()
    {
        Approval approval = (await Approvals.PendingForRoleAsync(RoleCodes.Office))[^1];
        await Approvals.DecideAsync(approval.Id, new ApprovalDecision(ItemVerdicts.Approve), Office.Id);
        await DeliverAsync();
    }

    /// <summary>
    /// The office answers the questions of a document: every line is bound to <paramref name="requestItemId"/> and
    /// the document is posted — which is what makes the module remember the wording (plan/16 §4).
    /// </summary>
    public async Task AnswerAsync(Delivery delivery, long requestItemId, bool substitution = false)
    {
        ArgumentNullException.ThrowIfNull(delivery);

        Approval approval = (await Approvals.PendingForRoleAsync(RoleCodes.Office))[^1];

        Dictionary<string, string> changes = new(StringComparer.Ordinal)
        {
            ["request_item_id"] = requestItemId.ToString(CultureInfo.InvariantCulture),
        };
        if (substitution)
        {
            changes["substitution"] = "true";
        }

        await Approvals.DecideAsync(
            approval.Id,
            new ApprovalDecision(
                ItemVerdicts.Approve,
                Items: [.. delivery.Lines.Select(line => new ItemVerdict(line.Id, ItemVerdicts.Approve, Changes: changes))]),
            Office.Id);
        await DeliverAsync();
    }

    /// <summary>A resource sheet written straight through the store, for the tests that start with one.</summary>
    public Task<SheetImport> SheetAsync(ObjectInfo site, params (string PosNo, string Name, string Unit, decimal Qty)[] positions) =>
        Resources.ImportAsync(
            site.Id,
            [.. positions.Select(static position => new SheetPosition(position.PosNo, position.Name, position.Unit, position.Qty, 0))],
            Office.Id,
            null,
            "test",
            0,
            0,
            Clock.UtcNow);

    /// <summary>The same, with the sheet's plan prices (kopecks) — what the cards of plan/15 §11 show.</summary>
    public Task<SheetImport> SheetAsync(ObjectInfo site, params (string PosNo, string Name, string Unit, decimal Qty, long PriceKop)[] positions) =>
        Resources.ImportAsync(
            site.Id,
            [.. positions.Select(static position => new SheetPosition(position.PosNo, position.Name, position.Unit, position.Qty, position.PriceKop))],
            Office.Id,
            null,
            "test",
            0,
            0,
            Clock.UtcNow);

    /// <summary>An inline button press by the foreman, routed by its prefix exactly as the dispatcher routes one.</summary>
    public Task<string?> TapAsync(string callbackData) => TapAsAsync(callbackData, Account);

    public async Task<string?> TapAsAsync(string callbackData, long account)
    {
        IncomingUpdate update = TestUpdates.Callback(callbackData, account, account, Bot);
        CallbackRouter router = Platform.Services.GetRequiredService<CallbackRouter>();
        return router.TryRoute(update, out ICallbackHandler? handler, out CallbackData? data)
            ? await handler!.HandleAsync(data!, update, CancellationToken.None)
            : null;
    }

    /// <summary>One pass of the outbox: what the platform queued — an approval card, a status event — is delivered.</summary>
    public Task DeliverAsync() => Platform.Worker.RunPassAsync(CancellationToken.None);

    /// <summary>Passes until nothing is due: the outbox sends one message per chat per pass.</summary>
    public async Task DrainAsync(int passes = 6)
    {
        for (int pass = 0; pass < passes && await Platform.Worker.RunPassAsync(CancellationToken.None) > 0; pass++)
        {
        }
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
        object? value = await command.ExecuteScalarAsync();
        return value is DBNull ? null : value;
    }

    public async Task ReloadAsync()
    {
        await Platform.ReloadAsync();
        Refresh();
    }

    public IReadOnlyList<string> MessagesTo(long chatId) =>
        [.. Telegram.Sent.Where(message => message.ChatId == chatId).Select(static message => WebUtility.HtmlDecode(message.Message.Text))];

    /// <summary>Every inline button any message to <paramref name="chatId"/> carried, in the order they were sent.</summary>
    public IReadOnlyList<InlineButton> InlineTo(long chatId) =>
        [.. Telegram.Sent.Where(message => message.ChatId == chatId).SelectMany(static message => message.Message.InlineKeyboard?.Rows.SelectMany(static row => row) ?? [])];

    public async ValueTask DisposeAsync()
    {
        await Platform.DisposeAsync();
        if (Directory.Exists(_dataDirectory))
        {
            Directory.Delete(_dataDirectory, recursive: true);
        }
    }

    private SentMessage? LastCard
    {
        get
        {
            string menu = Text("menu.what", Foreman.FullName);
            return Telegram.Sent.LastOrDefault(message =>
                message.ChatId == Account
                && !WebUtility.HtmlDecode(message.Message.Text).Contains(menu, StringComparison.Ordinal));
        }
    }

    private Task HandleAsync(IncomingUpdate update) => Platform.Engine.HandleAsync(update, CancellationToken.None);

    private void Refresh()
    {
        Foreman = Platform.UserDirectory.FindById(Foreman.Id) ?? Foreman;
        Other = Platform.UserDirectory.FindById(Other.Id) ?? Other;
        Office = Platform.UserDirectory.FindById(Office.Id) ?? Office;
    }

    /// <summary>The smallest workbook a test can send (see <see cref="TestWorkbook"/>); kept here by name for the tests that call it.</summary>
    public static byte[] Workbook(IReadOnlyList<IReadOnlyList<string>> rows) => TestWorkbook.Build(rows);
}
