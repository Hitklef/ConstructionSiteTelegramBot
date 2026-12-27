using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Expenses.Application.Abstractions;
using IBK.Bots.Expenses.Application.Prepared;
using IBK.Bots.Expenses.Infrastructure;
using IBK.Bots.Expenses.Infrastructure.Callbacks;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace IBK.Bots.Expenses.Tests.Contracts;

/// <summary>
/// The security contract of part 24 against the real module (plan/13 §7, SECURITY §8): a stranger and an inactive
/// person get nothing of it, oversize inputs never reach it, a flood does not delay the other foreman — and every
/// button of its cards, pressed with another person's submission in the payload, changes neither that submission
/// nor its records nor the platform's tables.
/// </summary>
public sealed class ExpensesModuleSecurityContractTests : SecurityContractTests<ExpensesModule>
{
    private readonly string _dataDirectory = Path.Combine(Path.GetTempPath(), "ibk-expenses-tests", Guid.NewGuid().ToString("N"));

    private long _othersCard;

    private long _othersWritten;

    protected override ExpensesModule CreateModule() => new();

    protected override void ConfigurePlatform(IServiceCollection services) =>
        ExpensesHarness.Configure(services, new FakeAiRuntime(), new FakeDrive(), _dataDirectory);

    /// <summary>Every action the handler parses, naming the other foreman's card and written submission, plus ids nobody owns.</summary>
    protected override IReadOnlyList<string> ForgedCallbacks =>
    [
        ExpensesCallbacks.Write(_othersCard),
        ExpensesCallbacks.Cancel(_othersCard),
        ExpensesCallbacks.Fix(_othersCard),
        ExpensesCallbacks.Card(_othersCard),
        ExpensesCallbacks.Amount(_othersCard),
        ExpensesCallbacks.Amount(_othersCard, 0),
        ExpensesCallbacks.Key(_othersCard, 0, "12"),
        ExpensesCallbacks.SetAmount(_othersCard, 0, "12345"),
        ExpensesCallbacks.Name(_othersCard),
        ExpensesCallbacks.Name(_othersCard, 1),
        ExpensesCallbacks.Date(_othersCard),
        ExpensesCallbacks.Currency(_othersCard),
        ExpensesCallbacks.SetCurrency(_othersCard, "EUR"),
        ExpensesCallbacks.Photo(_othersCard),
        ExpensesCallbacks.Answer(_othersCard),
        ExpensesCallbacks.Undo(_othersWritten),
        ExpensesCallbacks.Write(987_654_321),
        ExpensesCallbacks.Undo(987_654_321),
        "ex:ok:not-a-number",
        "ex:setamt:" + _othersCard.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":i0_9999999999999",
    ];

    protected override async Task ArrangeAsync(MasterDataHarness platform, UserInfo foreman, UserInfo other, ObjectInfo site)
    {
        ISubmissionStore submissions = platform.Services.GetRequiredService<ISubmissionStore>();
        IRecordStore records = platform.Services.GetRequiredService<IRecordStore>();
        long bot = platform.Bots.Require("main");
        DateTimeOffset now = platform.Clock!.UtcNow;
        PreparedSubmission prepared = new(
            [new PreparedItem("Цемент М500", 48_000, "UAH"), new PreparedItem("Цвяхи", 12_000, "UAH")],
            null,
            new DateOnly(2026, 9, 18),
            null,
            0.95,
            []);

        // The other foreman's card, waiting for ✅ — the row every button above names.
        (Submission card, _) = await submissions.CreateAsync(new NewSubmission(bot, OtherForemanAccount, 5001, other.Id, site.Id, "photo", null, "BAACother1", "other1", Guid.CreateVersion7()), now);
        await submissions.SavePreparedAsync(card.Id, prepared, null, null, "needs_confirmation");
        _othersCard = card.Id;

        // And their written submission, inside the cancel window — the one ↩️ names.
        (Submission written, _) = await submissions.CreateAsync(new NewSubmission(bot, OtherForemanAccount, 5002, other.Id, site.Id, "text", "цемент 480", null, null, Guid.CreateVersion7()), now);
        await submissions.SavePreparedAsync(written.Id, prepared, null, null, "needs_confirmation");
        Assert.NotEmpty(await records.WriteAsync((await submissions.FindAsync(written.Id))!, prepared, now));
        _othersWritten = written.Id;
    }

    /// <summary>The platform's fingerprint plus this module's: every submission with its status and prepared document, every record with its status, the index.</summary>
    protected override async Task<string> SnapshotAsync(MasterDataHarness platform)
    {
        string core = await base.SnapshotAsync(platform);
        await using NpgsqlConnection connection = await platform.OpenOwnerAsync();
        await using NpgsqlCommand command = new(
            """
            SELECT (SELECT coalesce(string_agg(id || ':' || status || ':' || coalesce(prepared::text, '') || ':' || coalesce(tg_file_unique_id, ''), ',' ORDER BY id), '') FROM expenses.submissions)
                || ' | ' || (SELECT coalesce(string_agg(id || ':' || status || ':' || amount_kop || ':' || currency || ':' || description, ',' ORDER BY id), '') FROM expenses.records)
                || ' | ' || (SELECT count(*) FROM expenses.receipt_index)
                || ' | ' || (SELECT count(*) FROM core.scheduled_jobs WHERE kind = 'expenses.process_submission')
            """,
            connection);
        return core + " || " + (string)(await command.ExecuteScalarAsync())!;
    }
}

/// <summary>
/// The notification contract of part 23 against the real module: "what did I send today?" in the platform's states,
/// every text in three languages, an acknowledgement and a result for a submission.
/// </summary>
public sealed class ExpensesModuleNotificationContractTests : NotificationContractTests<ExpensesModule>
{
    private readonly string _dataDirectory = Path.Combine(Path.GetTempPath(), "ibk-expenses-tests", Guid.NewGuid().ToString("N"));

    protected override ExpensesModule CreateModule() => new();

    protected override void ConfigurePlatform(IServiceCollection services) =>
        ExpensesHarness.Configure(services, new FakeAiRuntime(), new FakeDrive(), _dataDirectory);

    /// <summary>One submission in each of the shapes the provider lists: written, waiting on the card, still processing.</summary>
    protected override async Task ArrangeAsync(MasterDataHarness platform, UserInfo foreman, ObjectInfo site)
    {
        ISubmissionStore submissions = platform.Services.GetRequiredService<ISubmissionStore>();
        IRecordStore records = platform.Services.GetRequiredService<IRecordStore>();
        long bot = platform.Bots.Require("main");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        PreparedSubmission prepared = new([new PreparedItem("Фарба", 320_000, "UAH")], "Епіцентр", DateOnly.FromDateTime(now.UtcDateTime), 320_000, 0.9, []);

        (Submission written, _) = await submissions.CreateAsync(new NewSubmission(bot, ForemanAccount, 7001, foreman.Id, site.Id, "photo", null, "BAACntf1", "ntf1", Guid.CreateVersion7()), now);
        await submissions.SavePreparedAsync(written.Id, prepared, null, null, "needs_confirmation");
        Assert.NotEmpty(await records.WriteAsync((await submissions.FindAsync(written.Id))!, prepared, now));

        (Submission waiting, _) = await submissions.CreateAsync(new NewSubmission(bot, ForemanAccount, 7002, foreman.Id, site.Id, "text", "фарба 3200", null, null, Guid.CreateVersion7()), now);
        await submissions.SavePreparedAsync(waiting.Id, prepared, null, null, "needs_confirmation");

        (Submission processing, _) = await submissions.CreateAsync(new NewSubmission(bot, ForemanAccount, 7003, foreman.Id, site.Id, "text", "валик 305", null, null, Guid.CreateVersion7()), now);
        Assert.True(await submissions.MarkProcessingAsync(processing.Id));
    }
}
