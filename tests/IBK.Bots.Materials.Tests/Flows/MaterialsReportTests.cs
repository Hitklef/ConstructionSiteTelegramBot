using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Infrastructure.Reports;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NpgsqlTypes;

namespace IBK.Bots.Materials.Tests.Flows;

/// <summary>
/// The materials report (plan/15 §13, the owner's layout of 2026-10-13): the four functions this module's migration
/// ships into schema <c>reports</c>, run as the engine runs them — through the read-only role — and the workbook
/// «📊 Звіт по матеріалах» sends, with the layout's sheets and sums.
/// </summary>
public sealed class MaterialsReportTests
{
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

    /// <summary>
    /// A site with an estimate, one request approved and ordered, one delivery note posted against it, one act, and
    /// one off-sheet line delivered: every column of the layout's «Звіт» has a figure to check.
    /// </summary>
    [DatabaseFact]
    public async Task ThePositionsFunctionComputesTheLayoutsColumnsAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ThePositionsFunctionComputesTheLayoutsColumnsAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100, 230_00), ("2", "Пісок річковий", "т", 12, 1_200_00));
        Request request = await bot.OrderedAsync("1 40. 2 5. скотч армований 10 шт");

        // The note: 30 bags at 250 — posted by the office; the tape in full; the sand not yet.
        bot.Reader.Reads("РН-1", bot.Today, "Будпостач", 9_500_00,
            ("Цемент М500", "мішок", 30, 250_00, 7_500_00),
            ("Скотч армований", "шт", 10, 200_00, 2_000_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);
        await bot.ApproveAsync();
        Assert.Equal(30m, await bot.DeliveredAsync(request.Items[0].Id));

        // An act closes 20 bags.
        IActStore acts = bot.Platform.Services.GetRequiredService<IActStore>();
        await acts.ImportAsync(bot.Site.Id, "1", bot.Today, [new("1", "Цемент М500", "мішок", 20, 0)], bot.Office.Id, null, bot.Clock.UtcNow);

        IReadOnlyList<IReadOnlyList<object?>> rows = await ReadAsync(bot, $"SELECT * FROM {MaterialsReportFunctions.Positions}(@objects)", bot.Site.Id);

        // The sheet's two positions first, then the off-sheet line as «Д-1».
        Assert.Equal(3, rows.Count);
        Assert.Equal(["1", "2", "Д-1"], rows.Select(static row => (string)row[1]!));
        Assert.Equal(["", "", "Так"], rows.Select(static row => (string)row[4]!));

        // Cement: plan 100, ordered 40, received 30, acted 20 → 10 on site, 10 expected, 60 still to order; bought 7 500 at
        // an average of 250 against a plan price of 230 → +8.7 %, and the remainder is worth 10 × 250.
        IReadOnlyList<object?> cement = rows[0];
        Assert.Equal((100m, 40m, 30m, 20m, 10m, 10m, 60m), (N(cement[5]), N(cement[6]), N(cement[7]), N(cement[8]), N(cement[9]), N(cement[10]), N(cement[11])));
        Assert.Equal((750_000L, 25_000L, 250_000L, 23_000L), ((long)cement[12]!, (long)cement[13]!, (long)cement[14]!, (long)cement[15]!));
        Assert.Equal(0.087m, N(cement[16]));
        Assert.Equal("Очікується поставка", cement[17]);

        // Sand: ordered, nothing arrived — expected 5, nothing bought, no price to compare.
        IReadOnlyList<object?> sand = rows[1];
        Assert.Equal((5m, 0m, 5m, 7m), (N(sand[6]), N(sand[7]), N(sand[10]), N(sand[11])));
        Assert.Null(sand[13]);
        Assert.Null(sand[16]);

        // Tape: no plan, delivered in full, not acted — the whole 2 000 is remainder, flagged as off the sheet.
        IReadOnlyList<object?> tape = rows[2];
        Assert.Null(tape[5]);
        Assert.Equal((10m, 10m, 0m, 10m, 0m), (N(tape[6]), N(tape[7]), N(tape[8]), N(tape[9]), N(tape[10])));
        Assert.Null(tape[11]);
        Assert.Equal(200_000L, (long)tape[14]!);
        Assert.Equal("Поза ПВР", tape[17]);
    }

    /// <summary>The three journals, and the labels every column carries for the renderer.</summary>
    [DatabaseFact]
    public async Task TheJournalsListRequestsReceiptsAndActsWithTheirLabelsAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheJournalsListRequestsReceiptsAndActsWithTheirLabelsAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100));
        Request request = await bot.OrderedAsync("1 40");
        bot.Reader.Reads("РН-7", bot.Today, "Будпостач", 2_500_00, ("Цемент М500", "мішок", 10, 250_00, 2_500_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);
        await bot.ApproveAsync();
        IActStore acts = bot.Platform.Services.GetRequiredService<IActStore>();
        await acts.ImportAsync(bot.Site.Id, "Акт №1", bot.Today, [new("1", "Цемент М500", "мішок", 5, 0)], bot.Office.Id, null, bot.Clock.UtcNow);

        IReadOnlyList<object?> line = Assert.Single(await ReadAsync(bot, $"SELECT * FROM {MaterialsReportFunctions.Requests}(@objects)", bot.Site.Id));
        Assert.Equal((request.PublicId, bot.Foreman.FullName, "1", "Цемент М500", 40m, "Погоджено"), ((string)line[2]!, (string)line[3]!, (string)line[4]!, (string)line[5]!, N(line[7]), (string)line[8]!));

        IReadOnlyList<object?> receipt = Assert.Single(await ReadAsync(bot, $"SELECT * FROM {MaterialsReportFunctions.Receipts}(@objects)", bot.Site.Id));
        Assert.Equal((request.PublicId, "РН-7", "Будпостач", "Цемент М500", 10m, 25_000L, 250_000L, "1", "Проведено"), ((string)receipt[2]!, (string)receipt[4]!, (string)receipt[5]!, (string)receipt[6]!, N(receipt[8]), (long)receipt[9]!, (long)receipt[10]!, (string)receipt[11]!, (string)receipt[13]!));

        IReadOnlyList<object?> acted = Assert.Single(await ReadAsync(bot, $"SELECT * FROM {MaterialsReportFunctions.Acts}(@objects)", bot.Site.Id));
        Assert.Equal(("Акт №1", bot.Today, "1", 5m, bot.Office.FullName), ((string)acted[1]!, (DateOnly)acted[2]!, (string)acted[3]!, N(acted[6]), (string)acted[7]!));

        // Every function carries the labels the renderer reads, and the read-only role may run all four.
        foreach (string function in new[] { MaterialsReportFunctions.Positions, MaterialsReportFunctions.Requests, MaterialsReportFunctions.Receipts, MaterialsReportFunctions.Acts })
        {
            string? comment = (string?)await bot.ScalarAsync($"SELECT obj_description('{function}(bigint[])'::regprocedure, 'pg_proc')");
            Assert.Contains("\"object_name\":{\"label\":\"Об'єкт\"}", comment, StringComparison.Ordinal);
        }

        // And without an object list they answer for every object.
        Assert.Single(await ReadAsync(bot, $"SELECT * FROM {MaterialsReportFunctions.Acts}(NULL)", null));
    }

    /// <summary>
    /// «📊 Звіт по матеріалах»: the estimator picks the object and gets the workbook — the summary sheet with the
    /// layout's figures and two blocks, then the journals and the estimate — as a document in the chat.
    /// </summary>
    [DatabaseFact]
    public async Task TheEstimatorGetsTheWorkbookAsADocumentAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheEstimatorGetsTheWorkbookAsADocumentAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100, 230_00));
        Request request = await bot.OrderedAsync("1 40. скотч армований 10 шт");
        bot.Reader.Reads("РН-1", bot.Today, "Будпостач", 9_500_00,
            ("Цемент М500", "мішок", 30, 250_00, 7_500_00),
            ("Скотч армований", "шт", 10, 200_00, 2_000_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);
        await bot.ApproveAsync();
        string Office(string key, params object?[] arguments) => bot.Platform.Texts.Resolve(key, bot.Office.Language, arguments);

        await bot.StartOperationAsync("materials.report");

        SentDocument sent = Assert.Single(bot.Telegram.Documents, document => document.ChatId == MaterialsHarness.OfficeAccount);
        Assert.EndsWith(".xlsx", sent.Document.FileName, StringComparison.Ordinal);
        Assert.Contains(bot.Site.Code, sent.Document.FileName, StringComparison.Ordinal);
        Assert.Contains(Office("materials.report.done", bot.Site.Name), bot.MessagesTo(MaterialsHarness.OfficeAccount)[^2], StringComparison.Ordinal);

        using ZipArchive package = new(new MemoryStream(sent.Content), ZipArchiveMode.Read);
        XElement workbook = Read(package, "xl/workbook.xml");
        Assert.Equal(
            [Office("materials.report.sheet.summary"), Office("materials.report.sheet.requests"), Office("materials.report.sheet.receipts"), Office("materials.report.sheet.acts"), Office("materials.report.sheet.estimate")],
            workbook.Descendants(Main + "sheet").Select(static sheet => sheet.Attribute("name")!.Value));

        // The first sheet: the title, the summary with the remainder worth 30 × 250 on the sheet (no act yet) and 10 × 200
        // beside it, then the two blocks under their headings.
        XElement summary = Read(package, "xl/worksheets/sheet1.xml");
        IReadOnlyList<string> texts = [.. summary.Descendants(Main + "t").Select(static t => t.Value)];
        Assert.Equal(Office("materials.report.workbook.title"), texts[0]);
        Assert.Contains(Office("materials.report.summary.left_sheet"), texts);
        Assert.Contains(Office("materials.report.block.sheet"), texts);
        Assert.Contains(Office("materials.report.block.off_sheet"), texts);
        Assert.Contains("Цемент М500", texts);
        Assert.Contains("Скотч армований", texts);
        Assert.Equal("7500", Value(summary, Office("materials.report.summary.left_sheet")));
        Assert.Equal("2000", Value(summary, Office("materials.report.summary.left_off_sheet")));
        Assert.Equal("9500", Value(summary, Office("materials.report.summary.left_total")));
        Assert.Equal("1", Value(summary, Office("materials.report.summary.expected")));

        // The journals carry their headers; the estimate is the sheet's one position.
        Assert.Contains("РН-1", Read(package, "xl/worksheets/sheet3.xml").Descendants(Main + "t").Select(static t => t.Value));
        Assert.Contains("Цемент М500", Read(package, "xl/worksheets/sheet5.xml").Descendants(Main + "t").Select(static t => t.Value));
    }

    /// <summary>A site nobody has given a sheet or a request yet gets a sentence, not an empty file.</summary>
    [DatabaseFact]
    public async Task AnObjectWithNothingOnItGetsNoFileAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(AnObjectWithNothingOnItGetsNoFileAsync));

        await bot.StartOperationAsync("materials.report");

        Assert.Empty(bot.Telegram.Documents);
        Assert.Contains(bot.Platform.Texts.Resolve("materials.report.empty", bot.Office.Language, bot.Site.Name), bot.MessagesTo(MaterialsHarness.OfficeAccount)[^2], StringComparison.Ordinal);
    }

    /// <summary>The same four reports are the engine's, for whoever opens 📈 Звіти with the office or admin role.</summary>
    [DatabaseFact]
    public async Task TheFourReportsAreSeededForTheEngineAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheFourReportsAreSeededForTheEngineAsync));
        IReports reports = bot.Platform.Services.GetRequiredService<IReports>();

        IReadOnlyList<ReportInfo> active = await reports.ActiveAsync(CancellationToken.None);
        foreach (string code in new[] { MaterialsReports.Positions, MaterialsReports.Requests, MaterialsReports.Receipts, MaterialsReports.Acts })
        {
            ReportInfo report = Assert.Single(active, report => report.Code == code);
            Assert.Equal("objects", Assert.Single(report.Parameters).Code);
            Assert.Equal(["office", "admin"], report.AllowedRoles);
        }
    }

    private static async Task<IReadOnlyList<IReadOnlyList<object?>>> ReadAsync(MaterialsHarness bot, string sql, long? objectId)
    {
        await using NpgsqlConnection connection = await bot.Platform.OpenReportsAsync();
        await using NpgsqlCommand command = new(sql, connection);
        if (sql.Contains("@objects", StringComparison.Ordinal))
        {
            command.Parameters.Add(new NpgsqlParameter("objects", NpgsqlDbType.Array | NpgsqlDbType.Bigint) { Value = objectId is { } id ? new[] { id } : DBNull.Value });
        }

        List<IReadOnlyList<object?>> rows = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            object?[] row = new object?[reader.FieldCount];
            for (int index = 0; index < row.Length; index++)
            {
                row[index] = reader.IsDBNull(index) ? null : reader.GetValue(index);
            }

            rows.Add(row);
        }

        return rows;
    }

    private static decimal N(object? value) => Convert.ToDecimal(value, CultureInfo.InvariantCulture);

    private static XElement Read(ZipArchive package, string entry)
    {
        using Stream content = package.GetEntry(entry)!.Open();
        using StreamReader reader = new(content, Encoding.UTF8);
        return XElement.Parse(reader.ReadToEnd());
    }

    /// <summary>The cell beside a summary label: the number as the spreadsheet stores it.</summary>
    private static string Value(XElement sheet, string label)
    {
        XElement row = sheet.Descendants(Main + "row").Single(row => row.Descendants(Main + "t").Any(t => t.Value == label));
        return row.Elements(Main + "c").ElementAt(1).Element(Main + "v")!.Value;
    }
}
