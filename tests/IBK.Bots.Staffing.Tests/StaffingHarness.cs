using System.Globalization;
using System.Net;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Core.Localization;
using IBK.Bots.Staffing.Application.Abstractions;
using IBK.Bots.Staffing.Domain;
using IBK.Bots.Staffing.Infrastructure;
using IBK.Bots.Staffing.Infrastructure.Flows;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace IBK.Bots.Staffing.Tests;

/// <summary>
/// The platform as the Host composes it for this module (plan/14 §7): a migrated database with the <c>staffing</c>
/// schema, one bot on a <see cref="FakeTelegramTransport"/>, a clock the test moves, and two foremen who share one
/// object and have one of their own. The person talks to the bot the way a thumb does and the test reads what came
/// back as they would read it. No AI, no Drive, no jobs — a timesheet is written while the person waits.
/// </summary>
internal sealed class StaffingHarness : IAsyncDisposable
{
    public const string Bot = "main";

    /// <summary>The foreman's Telegram account and, as in every private chat, the chat id.</summary>
    public const long Account = 100;

    /// <summary>A second foreman on the same first object — the one whose report a forged payload names.</summary>
    public const long OtherAccount = 200;

    private StaffingHarness(MasterDataHarness platform)
    {
        Platform = platform;
    }

    public MasterDataHarness Platform { get; }

    public UserInfo Foreman { get; private set; } = null!;

    public UserInfo Other { get; private set; } = null!;

    /// <summary>The objects both foremen are assigned to, in the order they were created.</summary>
    public IReadOnlyList<ObjectInfo> Sites { get; private set; } = [];

    public ObjectInfo Site => Sites[0];

    public ControllableClock Clock => Platform.Clock!;

    public FakeTelegramTransport Telegram => Platform.Transport!;

    public ReportService Service => Platform.Services.GetRequiredService<ReportService>();

    public IReportStore Reports => Platform.Services.GetRequiredService<IReportStore>();

    /// <summary>Everything the foreman was sent, oldest first, as they read it (the renderer's HTML decoded).</summary>
    public IReadOnlyList<string> Messages => MessagesTo(Account);

    public string Last => Messages.Count > 0 ? Messages[^1] : string.Empty;

    /// <summary>The captions of the bottom keyboard the foreman last got.</summary>
    public IReadOnlyList<string> Buttons =>
        [.. Telegram.Sent.LastOrDefault(static message => message.ChatId == Account && message.Message.ReplyKeyboard is not null)?.Message.ReplyKeyboard!.Rows.SelectMany(static row => row) ?? []];

    /// <summary>
    /// The last message that is not the main menu — what the person is actually reading. A flow finishes by sending
    /// its result and then the menu, so the card is one message back; a ↩️ press edits the card and it is the last
    /// message again. Both are the same thing to the person, and this is it.
    /// </summary>
    public string Card => LastCard is { } card ? WebUtility.HtmlDecode(card.Message.Text) : string.Empty;

    /// <summary>The buttons under <see cref="Card"/>; empty when it carried none.</summary>
    public IReadOnlyList<InlineButton> Inline =>
        [.. LastCard?.Message.InlineKeyboard?.Rows.SelectMany(static row => row) ?? []];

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

    public string Text(string key, params object?[] arguments) => Platform.Texts.Resolve(key, Foreman.Language, arguments);

    /// <param name="purpose">Names the test database.</param>
    /// <param name="sites">How many objects the foremen share; one means the picker skips itself.</param>
    /// <param name="clock">A clock of the test's own; the default is a Monday morning in September 2026.</param>
    public static async Task<StaffingHarness> StartAsync(string purpose, int sites = 1, ControllableClock? clock = null)
    {
        MasterDataHarness platform = await MasterDataHarness.CreateAsync(
            purpose,
            clock: clock ?? new ControllableClock(new DateTimeOffset(2026, 9, 21, 6, 0, 0, TimeSpan.Zero)),
            bot: Bot,
            modules: [new StaffingModule()]);

        StaffingHarness harness = new(platform);
        List<ObjectInfo> objects = [];
        string[] names = ["Соняшник", "Волошка", "Барвінок"];
        for (int index = 0; index < sites; index++)
        {
            objects.Add((await platform.Objects.CreateAsync(
                new NewObject($"S{index.ToString(CultureInfo.InvariantCulture)}", names[index % names.Length]),
                actorUserId: null)).Value);
        }

        IReadOnlyList<long> ids = [.. objects.Select(static site => site.Id)];
        harness.Sites = objects;
        harness.Foreman = (await platform.Users.CreateAsync(new NewUser("Петро Прораб", "+380501234567", RoleCodes.Foreman, ids, TelegramUserId: Account), actorUserId: null)).Value;
        harness.Other = (await platform.Users.CreateAsync(new NewUser("Іван Інший", "+380671234567", RoleCodes.Foreman, [objects[0].Id], TelegramUserId: OtherAccount), actorUserId: null)).Value;
        await platform.ReloadAsync();
        harness.Refresh();
        return harness;
    }

    /// <summary>The person typed something; a leading slash makes it a command.</summary>
    public Task SendAsync(string text) =>
        text.StartsWith('/')
            ? HandleAsync(TestUpdates.Command(text[1..], null, Account, Account, Bot))
            : HandleAsync(TestUpdates.Text(text, Account, Account, Bot));

    /// <summary>From wherever the person is to the first screen of the report flow.</summary>
    public async Task OpenAsync()
    {
        await SendAsync("/start");
        await SendAsync(Text(StaffingTexts.Menu));
    }

    /// <summary>Object (when there is a choice), «📅 Сьогодні», the names — the whole of handing a timesheet in.</summary>
    public async Task ReportAsync(string names, string? site = null, string? day = null)
    {
        await OpenAsync();
        if (Sites.Count > 1)
        {
            await SendAsync(Buttons.First(caption => caption.Contains(site ?? Site.Name, StringComparison.Ordinal)));
        }

        await SendAsync(day ?? Text("date.today", Formats.Day(Formats.Today(Clock))));
        await SendAsync(names);
    }

    /// <summary>An inline button press by the foreman, routed by its prefix exactly as the dispatcher routes one.</summary>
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

    /// <summary>Presses the button under the last message whose caption is the given text key.</summary>
    public Task<string?> PressAsync(string captionKey, params object?[] arguments)
    {
        string caption = Text(captionKey, arguments);
        InlineButton button = Inline.FirstOrDefault(candidate => candidate.Caption == caption)
            ?? throw new InvalidOperationException($"No button «{caption}» under the last message; the buttons are: {string.Join(" | ", Inline.Select(static candidate => candidate.Caption))}");
        return TapAsync(button.CallbackData);
    }

    /// <summary>A report written straight through the store, for the tests that start after one exists.</summary>
    public async Task<StaffingReport> WrittenAsync(UserInfo person, ObjectInfo site, DateOnly day, params string[] names)
    {
        ReportWrite write = await Reports.SubmitAsync(
            new NewReport(
                site.Id,
                person.Id,
                day,
                [.. names.Select(static name => PersonName.From(name)!)],
                Platform.Bots.Require(Bot),
                person.TelegramUserId!.Value,
                Random.Shared.Next(1000, 100_000)),
            Clock.UtcNow);
        return write.Report;
    }

    public async Task<int> CountAsync(string sql)
    {
        await using NpgsqlConnection connection = await Platform.OpenOwnerAsync();
        await using NpgsqlCommand command = new(sql, connection);
        return (int)(long)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>One value of one row, for the assertions a store's API does not expose.</summary>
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

    public ValueTask DisposeAsync() => Platform.DisposeAsync();

    private Task HandleAsync(IncomingUpdate update) => Platform.Engine.HandleAsync(update, CancellationToken.None);

    private void Refresh()
    {
        Foreman = Platform.UserDirectory.FindById(Foreman.Id) ?? Foreman;
        Other = Platform.UserDirectory.FindById(Other.Id) ?? Other;
    }
}
