using System.Globalization;
using IBK.Bots.Core.Abstractions.Reports;

namespace IBK.Bots.Reporting.Tests;

/// <summary>A report to draw. It carries Ukrainian text on purpose: that is the whole reason both renderers exist.</summary>
internal static class Tables
{
    public static readonly DateTimeOffset RunAt = new(2026, 9, 21, 7, 30, 0, TimeSpan.Zero);

    public static IReadOnlyList<ReportColumn> Columns { get; } =
    [
        new("object_name", "Об'єкт", ReportColumnFormats.Text),
        new("work_date", "День", ReportColumnFormats.Date),
        new("people_count", "Людей", ReportColumnFormats.Number),
        new("amount_kop", "Сума", ReportColumnFormats.Money),
        new("people", "Хто працював", ReportColumnFormats.Text),
    ];

    public static ReportTable Sample(int rows = 3, bool truncated = false, bool totals = true, IReadOnlyList<ReportColumn>? columns = null)
    {
        IReadOnlyList<ReportColumn> shape = columns ?? Columns;
        List<IReadOnlyList<ReportCell>> lines = [];
        decimal money = 0;
        int people = 0;

        for (int index = 0; index < rows; index++)
        {
            DateOnly day = new(2026, 9, 1 + (index % 28));
            decimal amount = 1234.56m + index;
            int count = 3 + (index % 4);
            money += amount;
            people += count;

            lines.Add(
            [
                new ReportCell(index % 2 == 0 ? "Соняшник" : "Волошка", index % 2 == 0 ? "Соняшник" : "Волошка"),
                new ReportCell(day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture), day),
                new ReportCell(count.ToString(CultureInfo.InvariantCulture), count),
                new ReportCell(amount.ToString("0.00", CultureInfo.InvariantCulture) + " ₴", amount),
                new ReportCell("Петренко П., Іваненко І. — ділянка №" + index.ToString(CultureInfo.InvariantCulture), null),
            ]);
        }

        List<ReportTotal> sums = totals
            ?
            [
                new ReportTotal(shape[2], people.ToString(CultureInfo.InvariantCulture)),
                new ReportTotal(shape[3], money.ToString("0.00", CultureInfo.InvariantCulture) + " ₴"),
            ]
            : [];

        return new ReportTable(
            "staffing.by_object",
            "Люди за об'єктами",
            "01.09.2026–21.09.2026 · 2 об'єкти · усі прораби",
            shape,
            lines,
            sums,
            truncated,
            RunAt);
    }

    /// <summary>A table of more columns than a page holds upright — what turns the PDF on its side.</summary>
    public static ReportTable Wide()
    {
        List<ReportColumn> columns =
        [
            .. Enumerable.Range(1, 9).Select(index => new ReportColumn(
                "c" + index.ToString(CultureInfo.InvariantCulture),
                "Колонка " + index.ToString(CultureInfo.InvariantCulture),
                ReportColumnFormats.Text)),
        ];

        List<IReadOnlyList<ReportCell>> rows =
        [
            [.. columns.Select(static column => new ReportCell("значення " + column.Name, column.Name))],
        ];

        return new ReportTable("wide", "Широкий звіт", string.Empty, columns, rows, [], false, RunAt);
    }
}
