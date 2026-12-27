using System.Globalization;
using System.Text.Json;

namespace IBK.Bots.Ai.Invoices;

/// <summary>One line of an invoice after normalisation: kopiykas, VAT included, with the row check's verdict.</summary>
/// <param name="Name">The name, verbatim from the document.</param>
/// <param name="Unit">The unit as written, if any.</param>
/// <param name="Qty">Quantity; rows with none are not lines.</param>
/// <param name="PriceKop">Unit price in kopiykas, VAT included, if the document had one.</param>
/// <param name="SumKop">Line total in kopiykas, VAT included; computed from quantity and price when the document had none.</param>
public sealed record RecognizedItem(string Name, string? Unit, double Qty, long? PriceKop, long? SumKop);

/// <summary>
/// A delivery note as the model read it and the code normalised it: header, lines and total,
/// everything in kopiykas and VAT included; the lines' sum (<see cref="RowsTotalKop"/>) against the document's total
/// is the arithmetic the office's card shows.
/// </summary>
/// <param name="Readable">Whether the model could read a delivery note at all; <see langword="false"/> with no items means "not this document".</param>
/// <param name="DocNo">The document number as written, without the № sign.</param>
/// <param name="DocDate">ISO date, when the document's date was recognisable.</param>
/// <param name="Supplier">The seller, short form.</param>
/// <param name="Items">The lines.</param>
/// <param name="TotalDocKop">The document's total, VAT included, in kopiykas.</param>
/// <param name="VatRecalculated">Whether the code multiplied prices up to "VAT included" because the document listed them without.</param>
/// <param name="Notes">What the model found unclear.</param>
public sealed record RecognizedInvoice(
    bool Readable,
    string? DocNo,
    string? DocDate,
    string? Supplier,
    IReadOnlyList<RecognizedItem> Items,
    long? TotalDocKop,
    bool VatRecalculated,
    string? Notes)
{
    /// <summary>The lines' totals added up (VAT included).</summary>
    public long RowsTotalKop => Items.Sum(static item => item.SumKop ?? 0);

    /// <summary>The photographs this paper is on, from 1, when it came as one of several (<see cref="RecognizedInvoiceSet"/>).</summary>
    public IReadOnlyList<int> Pages { get; init; } = [];
}

/// <summary>
/// Several photographs read in one go (plan/16 §10, 2026-10-07): every delivery note on them, each with its own
/// header, lines and pages. A foreman photographs what arrived — one paper over three pages, or three papers — and the
/// model says which is which.
/// </summary>
/// <param name="Readable">Whether anything on the photographs was a delivery note with lines.</param>
/// <param name="Documents">The papers, in the order of their first page; only those with lines.</param>
/// <param name="Notes">What the model found unclear — a page that is no delivery note, a torn corner.</param>
public sealed record RecognizedInvoiceSet(bool Readable, IReadOnlyList<RecognizedInvoice> Documents, string? Notes);

/// <summary>The tolerance of the two arithmetic checks: 0.1 % or 10 kopiykas — a document's rounding and a VAT recalculation, no more.</summary>
public static class InvoiceMath
{
    public static bool Approximately(long actualKop, long expectedKop)
    {
        long tolerance = Math.Max(10, (long)Math.Round(Math.Abs(expectedKop) * 0.001));
        return Math.Abs(actualKop - expectedKop) <= tolerance;
    }

    public static long ToKop(double amount) => (long)Math.Round(amount * 100, MidpointRounding.AwayFromZero);
}

/// <summary>
/// The model's JSON for an invoice → <see cref="RecognizedInvoice"/>: dates
/// in any of the spellings a Ukrainian document uses, numbers with commas, rows without a quantity dropped as
/// footers, and the whole thing brought to "VAT included" — by the ratio of the two totals when the document has
/// both, by 1.2 when it has not, and never twice.
/// </summary>
internal static class InvoicePayload
{
    private static readonly string[] DateFormats = ["yyyy-MM-dd", "dd.MM.yyyy", "d.M.yyyy", "dd/MM/yyyy", "yyyy.MM.dd", "dd.MM.yy"];

    public static RecognizedInvoice Parse(string payloadJson)
    {
        using JsonDocument document = JsonDocument.Parse(payloadJson);
        return ParseDocument(document.RootElement);
    }

    /// <summary>
    /// The answer of <c>materials.extract_invoices</c>: <c>documents</c>, each read exactly as one invoice is. An answer
    /// in the one-invoice shape (no <c>documents</c>, the header and <c>items</c> at the top) is read as one paper, so a
    /// model that forgets the wrapper still gives a result.
    /// </summary>
    public static RecognizedInvoiceSet ParseSet(string payloadJson)
    {
        using JsonDocument document = JsonDocument.Parse(payloadJson);
        JsonElement root = document.RootElement;
        string? notes = Text(root, "notes");

        List<RecognizedInvoice> papers = [];
        if (root.TryGetProperty("documents", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement element in list.EnumerateArray())
            {
                RecognizedInvoice paper = ParseDocument(element);
                if (paper.Readable)
                {
                    papers.Add(paper);
                }
            }
        }
        else if (root.TryGetProperty("items", out _))
        {
            RecognizedInvoice single = ParseDocument(root);
            if (single.Readable)
            {
                papers.Add(single);
            }
        }

        bool readable = (Bool(root, "readable") ?? true) && papers.Count > 0;
        return new RecognizedInvoiceSet(readable, papers, notes);
    }

    private static RecognizedInvoice ParseDocument(JsonElement root)
    {
        bool readable = Bool(root, "readable") ?? true;
        string? docNo = Text(root, "doc_no");
        string? docDate = NormalizeDate(Text(root, "doc_date"));
        string? supplier = Text(root, "supplier");
        bool? includesVat = Bool(root, "prices_include_vat");
        double? total = Number(root, "total");
        double? totalWithVat = Number(root, "total_with_vat");
        string? notes = Text(root, "notes");

        // The rows as written; the VAT factor is decided after their sum is known.
        List<(string Name, string? Unit, double Qty, double? Price, double? Sum)> raw = [];
        if (root.TryGetProperty("items", out JsonElement itemsElement) && itemsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement element in itemsElement.EnumerateArray())
            {
                string? name = Text(element, "name");
                double qty = Number(element, "qty") ?? 0;
                if (string.IsNullOrWhiteSpace(name) || qty <= 0)
                {
                    continue; // a footer, a subtotal, an empty cell — not a line
                }

                raw.Add((name.Trim(), Text(element, "unit")?.Trim(), qty, Number(element, "price"), Number(element, "sum")));
            }
        }

        // "VAT included": when the model says the prices are without VAT, the rows' sum is checked against "total with
        // VAT" first — rows that already agree with it are not multiplied a second time (a wrongly set flag); otherwise
        // the factor is total_with_vat / total, and 1.2 when the document names neither.
        double factor = 1.0;
        bool recalculated = false;
        if (includesVat == false)
        {
            double rowsRaw = raw.Sum(static row => row.Sum ?? (row.Price is { } price ? row.Qty * price : 0));
            bool rowsMatchWithVat = totalWithVat is { } withVat && withVat > 0
                && InvoiceMath.Approximately(InvoiceMath.ToKop(rowsRaw), InvoiceMath.ToKop(withVat));
            if (!rowsMatchWithVat)
            {
                recalculated = true;
                factor = total is > 0 && totalWithVat is > 0 ? totalWithVat.Value / total.Value : 1.2;
            }
        }

        List<RecognizedItem> items = new(raw.Count);
        foreach ((string name, string? unit, double qty, double? price, double? sum) in raw)
        {
            long? priceKop = price is { } unitPrice ? InvoiceMath.ToKop(unitPrice * factor) : null;
            long? sumKop = sum is { } lineSum ? InvoiceMath.ToKop(lineSum * factor) : priceKop is { } perUnit ? (long)Math.Round(qty * perUnit) : null;
            items.Add(new RecognizedItem(name, unit, qty, priceKop, sumKop));
        }

        long? totalDocKop = totalWithVat is { } grand ? InvoiceMath.ToKop(grand)
            : total is { } plain ? InvoiceMath.ToKop(plain * factor)
            : null;

        List<int> pages = [];
        if (root.TryGetProperty("pages", out JsonElement pagesElement) && pagesElement.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement page in pagesElement.EnumerateArray())
            {
                if (page.ValueKind == JsonValueKind.Number && page.TryGetInt32(out int number) && number > 0)
                {
                    pages.Add(number);
                }
            }
        }

        return new RecognizedInvoice(readable && items.Count > 0, docNo?.Trim(), docDate, supplier?.Trim(), items, totalDocKop, recalculated, notes)
        {
            Pages = pages,
        };
    }

    private static string? NormalizeDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return DateTime.TryParseExact(raw.Trim(), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date)
            ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : null;
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool? Bool(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;

    private static double? Number(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number => value.GetDouble(),
            JsonValueKind.String when double.TryParse(
                value.GetString()?.Replace(',', '.').Replace(" ", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double parsed) => parsed,
            _ => null,
        };
    }
}
