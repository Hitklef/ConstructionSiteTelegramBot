using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Localization;
using Npgsql;

namespace IBK.Bots.Core.Reports;

/// <summary>
/// How a row of PostgreSQL becomes a row somebody reads (plan/19 §4). Two decisions live here and nowhere else.
/// <para>
/// The first: a column's label and format come from the function's own <c>COMMENT</c> (DB_SCHEMA §5), because the
/// person who wrote the query is the person who knows that <c>amount_kop</c> is money. What the comment does not
/// say is guessed from the type, so a report shipped without one still reads.
/// </para>
/// <para>
/// The second: every value is formatted once, here, in the reader's language and in Kyiv's time — and the raw value
/// is kept beside it, so that a spreadsheet gets numbers and dates rather than a grid of strings.
/// </para>
/// </summary>
public static class ReportValues
{
    /// <summary>The columns as the function's comment describes them; an absent or unreadable comment describes none.</summary>
    public static IReadOnlyList<ReportColumn> Describe(string? comment)
    {
        if (string.IsNullOrWhiteSpace(comment))
        {
            return [];
        }

        JsonObject? described;
        try
        {
            described = JsonNode.Parse(comment) as JsonObject;
        }
        catch (JsonException)
        {
            return [];
        }

        if (described is null)
        {
            return [];
        }

        List<ReportColumn> columns = [];
        foreach ((string name, JsonNode? node) in described)
        {
            if (node is not JsonObject description)
            {
                continue;
            }

            string label = Read(description, "label") ?? Humanise(name);
            string format = Read(description, "format") is { } written && ReportColumnFormats.IsKnown(written)
                ? written
                : ReportColumnFormats.Text;
            columns.Add(new ReportColumn(name, label, format));
        }

        return columns;
    }

    /// <summary>
    /// A header for a column nobody described: the SQL name with its underscores opened up. It is deliberately not
    /// translated — inventing a Ukrainian word for <c>total_kop</c> would be worse than showing the column's name.
    /// </summary>
    public static string Humanise(string name) => name.Replace('_', ' ');

    /// <summary>What kind of column this is, when the comment did not say: the type says most of it, the name the rest.</summary>
    public static string Guess(Type type, string name)
    {
        ArgumentNullException.ThrowIfNull(type);

        if (name.EndsWith("_kop", StringComparison.Ordinal))
        {
            return ReportColumnFormats.Money;
        }

        return type switch
        {
            _ when type == typeof(DateOnly) => ReportColumnFormats.Date,
            _ when type == typeof(DateTime) || type == typeof(DateTimeOffset) => ReportColumnFormats.DateTime,
            _ when type == typeof(int) || type == typeof(long) || type == typeof(short) => ReportColumnFormats.Number,
            _ when type == typeof(decimal) || type == typeof(double) || type == typeof(float) => ReportColumnFormats.Number,
            _ => ReportColumnFormats.Text,
        };
    }

    /// <summary>One row, formatted.</summary>
    public static IReadOnlyList<ReportCell> Row(NpgsqlDataReader reader, IReadOnlyList<ReportColumn> columns, string language)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(columns);

        ReportCell[] cells = new ReportCell[columns.Count];
        for (int index = 0; index < columns.Count; index++)
        {
            cells[index] = reader.IsDBNull(index)
                ? ReportCell.Empty
                : Cell(reader.GetValue(index), columns[index].Format, language);
        }

        return cells;
    }

    /// <summary>One value, formatted the way its column says.</summary>
    public static ReportCell Cell(object value, string format, string language)
    {
        ArgumentNullException.ThrowIfNull(value);

        return format switch
        {
            ReportColumnFormats.Money when TryLong(value, out long kopiykas) => new ReportCell(Formats.Money(kopiykas, language), kopiykas / 100m),
            ReportColumnFormats.Date when value is DateOnly day => new ReportCell(Formats.FullDay(day), day),
            ReportColumnFormats.Date when value is DateTime moment => new ReportCell(Formats.FullDay(DateOnly.FromDateTime(moment)), DateOnly.FromDateTime(moment)),
            ReportColumnFormats.DateTime when value is DateTimeOffset instant => new ReportCell(Moment(instant), Formats.Local(instant).DateTime),
            ReportColumnFormats.DateTime when value is DateTime moment => new ReportCell(Moment(new DateTimeOffset(moment, TimeSpan.Zero)), moment),
            ReportColumnFormats.Percent when TryDecimal(value, out decimal fraction) =>
                new ReportCell((fraction * 100m).ToString("0.#", CultureInfo.InvariantCulture) + "%", fraction),
            ReportColumnFormats.Number when TryDecimal(value, out decimal number) => new ReportCell(Number(number), number),
            _ => new ReportCell(value.ToString() ?? string.Empty, value),
        };
    }

    /// <summary>The sums under the table: one per money or number column that has something to add up.</summary>
    public static IReadOnlyList<ReportTotal> Totals(
        IReadOnlyList<ReportColumn> columns,
        IReadOnlyList<IReadOnlyList<ReportCell>> rows,
        string language)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);

        List<ReportTotal> totals = [];
        for (int index = 0; index < columns.Count; index++)
        {
            ReportColumn column = columns[index];
            if (!ReportColumnFormats.IsAddable(column.Format))
            {
                continue;
            }

            decimal sum = 0;
            bool any = false;
            foreach (IReadOnlyList<ReportCell> row in rows)
            {
                if (index < row.Count && row[index].Value is { } value && TryDecimal(value, out decimal number))
                {
                    sum += number;
                    any = true;
                }
            }

            if (any)
            {
                totals.Add(new ReportTotal(
                    column,
                    column.Format == ReportColumnFormats.Money
                        ? Formats.Money((long)Math.Round(sum * 100m, MidpointRounding.AwayFromZero), language)
                        : Number(sum)));
            }
        }

        return totals;
    }

    /// <summary>Whole numbers without a tail, fractions with as much of one as they have.</summary>
    public static string Number(decimal value) =>
        value == decimal.Truncate(value)
            ? value.ToString("0", CultureInfo.InvariantCulture)
            : value.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Moment(DateTimeOffset instant) => Formats.Local(instant).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);

    private static string? Read(JsonObject description, string name) =>
        description.TryGetPropertyValue(name, out JsonNode? node) && node is JsonValue value ? value.ToString() : null;

    private static bool TryLong(object value, out long number)
    {
        switch (value)
        {
            case long exact:
                number = exact;
                return true;
            case int small:
                number = small;
                return true;
            case short tiny:
                number = tiny;
                return true;
            case decimal wide:
                number = (long)wide;
                return true;
            default:
                number = 0;
                return false;
        }
    }

    private static bool TryDecimal(object value, out decimal number)
    {
        switch (value)
        {
            case decimal exact:
                number = exact;
                return true;
            case long whole:
                number = whole;
                return true;
            case int small:
                number = small;
                return true;
            case short tiny:
                number = tiny;
                return true;
            case double wide:
                number = (decimal)wide;
                return true;
            case float narrow:
                number = (decimal)narrow;
                return true;
            default:
                number = 0;
                return false;
        }
    }
}
