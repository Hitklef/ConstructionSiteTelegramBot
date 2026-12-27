using IBK.Bots.Core.Localization;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Materials.Tests.Flows;

/// <summary>
/// «📑 Акт» (plan/15 §13, 2026-10-13): the estimator names an act, dates it and sends its resource sheet; the act is
/// stored with its positions, a second upload of the same number replaces the first without deleting it, and the
/// positions the sheet does not know are counted so the uploader hears about them.
/// </summary>
public sealed class ActImportTests
{
    private static readonly string[][] ActSheet =
    [
        ["№ поз.", "Найменування", "Од. вим.", "К-сть"],
        ["1", "Цемент М500", "мішок", "30"],
        ["2", "Пісок річковий", "т", "4"],
        ["Д-1", "Скотч армований", "шт", "3"],
    ];

    [DatabaseFact]
    public async Task TheEstimatorUploadsAnActAndItIsStoredWithItsPositionsAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheEstimatorUploadsAnActAndItIsStoredWithItsPositionsAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100), ("2", "Пісок річковий", "т", 12));
        string Office(string key, params object?[] arguments) => bot.Platform.Texts.Resolve(key, bot.Office.Language, arguments);

        // One object, so the picker fills itself in; the number, the date, the file.
        await bot.StartOperationAsync("materials.import_act");
        Assert.Contains(Office("materials.act.no.what", bot.Site.Name), bot.MessagesTo(MaterialsHarness.OfficeAccount)[^1], StringComparison.Ordinal);
        await bot.SendAsAsync(new string('x', 65), MaterialsHarness.OfficeAccount);
        Assert.Contains(Office("materials.act.no.hint", "64"), bot.MessagesTo(MaterialsHarness.OfficeAccount)[^1], StringComparison.Ordinal);
        await bot.SendAsAsync("Акт №3", MaterialsHarness.OfficeAccount);
        Assert.Contains(Office("materials.act.date.what", "Акт №3"), bot.MessagesTo(MaterialsHarness.OfficeAccount)[^1], StringComparison.Ordinal);

        // An act is never dated ahead.
        DateOnly today = bot.Today;
        await bot.SendAsAsync(Formats.FullDay(today.AddDays(1)), MaterialsHarness.OfficeAccount);
        Assert.Contains(Office("date.future"), bot.MessagesTo(MaterialsHarness.OfficeAccount)[^1], StringComparison.Ordinal);
        await bot.SendAsAsync(Formats.Day(today.AddDays(-2)), MaterialsHarness.OfficeAccount);
        Assert.Contains(Office("materials.act.file.what", "Акт №3", Formats.FullDay(today.AddDays(-2)), bot.Site.Name), bot.MessagesTo(MaterialsHarness.OfficeAccount)[^1], StringComparison.Ordinal);

        await bot.DocumentAsync(ActSheet);

        IActStore acts = bot.Platform.Services.GetRequiredService<IActStore>();
        Act act = Assert.Single(await acts.CurrentAsync(bot.Site.Id));
        Assert.Equal(("Акт №3", today.AddDays(-2), 3, bot.Office.Id), (act.ActNo, act.ActDate, act.Positions, act.UploadedBy));
        Assert.Equal(3, await bot.CountAsync($"SELECT count(*) FROM materials.act_items WHERE act_id = {act.Id}"));
        Assert.Equal(30m, (decimal)(await bot.ScalarAsync($"SELECT qty FROM materials.act_items WHERE act_id = {act.Id} AND pos_no = '1'"))!);

        // The result names the act and says which line the sheet does not know; the file is the platform's.
        string done = Assert.Single(bot.MessagesTo(MaterialsHarness.OfficeAccount), message => message.Contains(Office("materials.act.done", "Акт №3", Formats.FullDay(today.AddDays(-2)), bot.Site.Name, "3"), StringComparison.Ordinal));
        Assert.Contains(Office("materials.act.off_sheet", "1"), done, StringComparison.Ordinal);
        Assert.DoesNotContain(Office("materials.act.replaced"), done, StringComparison.Ordinal);
        Assert.NotNull(act.SourceFileId);
        Assert.Equal("act|document|1", await bot.ScalarAsync($"SELECT coalesce(subject_type, '-') || '|' || kind || '|' || page_no FROM core.files WHERE id = {act.SourceFileId}"));
    }

    [DatabaseFact]
    public async Task TheSameActUploadedAgainReplacesTheEarlierUploadAndKeepsItAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheSameActUploadedAgainReplacesTheEarlierUploadAndKeepsItAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100));
        IActStore acts = bot.Platform.Services.GetRequiredService<IActStore>();

        await UploadAsync(bot, "3", ActSheet);
        Act first = Assert.Single(await acts.CurrentAsync(bot.Site.Id));

        // Case does not make a different act; the corrected sheet is what counts from now on.
        string[][] corrected = [["№ поз.", "Найменування", "Од. вим.", "К-сть"], ["1", "Цемент М500", "мішок", "35"]];
        await UploadAsync(bot, "3", corrected);

        Act current = Assert.Single(await acts.CurrentAsync(bot.Site.Id));
        Assert.NotEqual(first.Id, current.Id);
        Assert.Equal(1, current.Positions);
        Assert.Equal(2, await bot.CountAsync("SELECT count(*) FROM materials.acts"));
        Assert.Equal(1, await bot.CountAsync($"SELECT count(*) FROM materials.acts WHERE id = {first.Id} AND superseded_at IS NOT NULL AND superseded_by = {current.Id}"));
        Assert.Contains(bot.MessagesTo(MaterialsHarness.OfficeAccount), message => message.Contains(bot.Platform.Texts.Resolve("materials.act.replaced", bot.Office.Language), StringComparison.Ordinal));

        // A different number is a second act beside it.
        await UploadAsync(bot, "4", corrected);
        Assert.Equal(2, (await acts.CurrentAsync(bot.Site.Id)).Count);
    }

    /// <summary>The same reader as the estimate's: a file that is not a workbook, or has no header, is refused where it was sent.</summary>
    [DatabaseFact]
    public async Task AFileThatIsNotAnActsSheetIsRefusedAndTheStepWaitsAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(AFileThatIsNotAnActsSheetIsRefusedAndTheStepWaitsAsync));
        await bot.StartOperationAsync("materials.import_act");
        await bot.SendAsAsync("1", MaterialsHarness.OfficeAccount);
        await bot.SendAsAsync(Formats.Day(bot.Today), MaterialsHarness.OfficeAccount);

        await bot.DocumentAsync([["Дата", "Сума"], ["01.09", "100"]]);

        Assert.Contains(
            bot.Platform.Texts.Resolve("materials.import.failed", bot.Office.Language, bot.Platform.Texts.Resolve("materials.import.no_header", bot.Office.Language)),
            bot.MessagesTo(MaterialsHarness.OfficeAccount)[^1],
            StringComparison.Ordinal);
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM materials.acts"));

        // The step is still there: the right file goes through.
        await bot.DocumentAsync(ActSheet);
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM materials.acts"));
    }

    private static async Task UploadAsync(MaterialsHarness bot, string number, string[][] rows)
    {
        await bot.StartOperationAsync("materials.import_act");
        await bot.SendAsAsync(number, MaterialsHarness.OfficeAccount);
        await bot.SendAsAsync(Formats.Day(bot.Today), MaterialsHarness.OfficeAccount);
        await bot.DocumentAsync(rows);
    }
}
