using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace IBK.Bots.Materials.Domain;

/// <summary>One worksheet read out of a workbook: its name and its rows, every cell as text.</summary>
public sealed record XlsxSheet(string Name, IReadOnlyList<IReadOnlyList<string>> Rows);

/// <summary>The sheet has more rows than the caller allowed (<c>limits.xlsx_max_rows</c>); it is refused whole, never cut.</summary>
public sealed class SheetTooLongException : Exception
{
    public SheetTooLongException()
        : this(XlsxRows.MaximumRows)
    {
    }

    public SheetTooLongException(int maximumRows)
        : base(string.Create(CultureInfo.InvariantCulture, $"The sheet has more than {maximumRows} rows"))
    {
        MaximumRows = maximumRows;
    }

    public SheetTooLongException(string message)
        : base(message)
    {
    }

    public SheetTooLongException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The ceiling that was exceeded.</summary>
    public int MaximumRows { get; }
}

/// <summary>
/// The smallest possible reader of an <c>.xlsx</c> file: an OpenXML package is a zip
/// holding <c>xl/workbook.xml</c> (the sheets), <c>xl/_rels/workbook.xml.rels</c> (which file each one is),
/// <c>xl/sharedStrings.xml</c> (the strings) and <c>xl/worksheets/sheetN.xml</c> (the cells). The first sheet is
/// read, because an AVK export puts the estimate first. Empty cells and gaps in the references (<c>r="C7"</c>) are
/// filled with empty strings, so a column index means the same thing on every row. Numbers arrive as invariant text
/// («215.5») and <see cref="ResourceSheet.Number"/> makes sense of the rest. Formulas are not evaluated — the
/// cached value is taken, which every estimate export has.
/// <para>
/// Where each part is comes from the package's relationships, not from the names Excel happens to use: the
/// workbook from <c>_rels/.rels</c>, the sheets and the strings from the workbook's own <c>.rels</c>, a target read
/// the way OPC reads it — from the package root when it starts with «/» (openpyxl, EPPlus and most libraries that
/// export estimates write <c>/xl/worksheets/sheet1.xml</c>), from the workbook's folder when it does not (Excel
/// writes <c>worksheets/sheet1.xml</c>). Until 2026-09-28 the absolute form was read as
/// <c>xl/xl/worksheets/sheet1.xml</c>, and every workbook written by a library was refused as having no sheet.
/// Part names compare without case, as OPC says they do.
/// </para>
/// <para>
/// A library would be nicer and there is none: <c>ClosedXML</c>, which plan/15 §5 names, cannot be restored in this
/// environment. Two hundred lines of <see cref="XmlReader"/> are the price, and they are read-only, streamed and
/// bounded, with DTD processing off — an <c>.xlsx</c> is an untrusted file (SECURITY §4).
/// </para>
/// </summary>
public static class XlsxRows
{
    /// <summary>
    /// The ceiling on rows when the caller names none. The Host passes <c>limits.xlsx_max_rows</c> (plan/05 §4)
    /// instead, so an administrator decides; either way a longer sheet is refused, not cut — an estimate imported
    /// without its last hundred lines would be a version somebody trusts and nobody checked.
    /// </summary>
    public const int MaximumRows = 20_000;

    /// <summary>Further right than this, estimates keep nothing but marks for the printer.</summary>
    public const int MaximumColumns = 64;

    private const string RelationshipsNamespace = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    /// <summary>Where a workbook is when its package does not say — which is where Excel puts it.</summary>
    private const string DefaultWorkbook = "xl/workbook.xml";

    /// <summary>
    /// Reads the first worksheet; anything that is not a workbook throws <see cref="InvalidDataException"/> (a broken
    /// part inside one throws <see cref="XmlException"/>), and a sheet with more than
    /// <paramref name="maximumRows"/> rows throws <see cref="SheetTooLongException"/>.
    /// </summary>
    public static XlsxSheet ReadFirstSheet(Stream stream, int maximumRows = MaximumRows)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumRows, 1);

        using ZipArchive zip = new(stream, ZipArchiveMode.Read);
        Parts parts = new(zip);
        string workbook = WorkbookPath(parts);
        IReadOnlyList<Relationship> links = ReadRelationships(parts, RelationshipsOf(workbook));
        List<string> shared = ReadSharedStrings(parts, SharedStringsPath(workbook, links));
        (string name, string relationship) = FirstSheet(parts, workbook);
        string path = SheetPath(workbook, links, relationship);
        ZipArchiveEntry entry = parts.Find(path)
            ?? throw new InvalidDataException($"The workbook has no sheet at {path}");
        using Stream sheet = entry.Open();
        return new XlsxSheet(name, ReadRows(sheet, shared, maximumRows));
    }

    /// <summary>
    /// Where a relationship's target is inside the package (ECMA-376 part 2, §9.3): from the root when it starts with
    /// «/», from the folder of the part whose relationships these are when it does not, with «.» and «..» folded.
    /// </summary>
    /// <param name="sourcePart">The part the relationships belong to (<c>xl/workbook.xml</c>); empty for the package.</param>
    /// <param name="target">The relationship's <c>Target</c>, as written.</param>
    public static string ResolveTarget(string sourcePart, string target)
    {
        ArgumentNullException.ThrowIfNull(sourcePart);
        ArgumentNullException.ThrowIfNull(target);

        string written = target.Replace('\\', '/');
        int slash = sourcePart.LastIndexOf('/');
        string folder = slash < 0 ? string.Empty : sourcePart[..(slash + 1)];
        string combined = written.StartsWith('/') ? written : folder + written;

        List<string> segments = [];
        foreach (string segment in combined.Split('/'))
        {
            if (segment.Length == 0 || segment == ".")
            {
                continue;
            }

            if (segment == "..")
            {
                if (segments.Count > 0)
                {
                    segments.RemoveAt(segments.Count - 1);
                }

                continue;
            }

            segments.Add(segment);
        }

        return string.Join('/', segments);
    }

    /// <summary>The column letters of a cell reference («BC7») as a zero-based index.</summary>
    public static int ColumnIndex(string cellReference)
    {
        ArgumentNullException.ThrowIfNull(cellReference);

        int index = 0;
        foreach (char ch in cellReference)
        {
            if (ch is >= 'A' and <= 'Z')
            {
                index = (index * 26) + (ch - 'A' + 1);
            }
            else if (ch is >= 'a' and <= 'z')
            {
                index = (index * 26) + (ch - 'a' + 1);
            }
            else
            {
                break;
            }
        }

        return Math.Max(0, index - 1);
    }

    private static XmlReaderSettings Settings(bool ignoreWhitespace) => new()
    {
        IgnoreWhitespace = ignoreWhitespace,
        IgnoreComments = true,
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
    };

    private static List<IReadOnlyList<string>> ReadRows(Stream sheet, List<string> shared, int maximumRows)
    {
        List<IReadOnlyList<string>> rows = [];
        using XmlReader reader = XmlReader.Create(sheet, Settings(ignoreWhitespace: true));
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "row")
            {
                continue;
            }

            // One row past the ceiling is all that has to be seen to know the file is too long; its cells are not read.
            if (rows.Count >= maximumRows)
            {
                throw new SheetTooLongException(maximumRows);
            }

            List<string> row = [];
            if (!reader.IsEmptyElement)
            {
                ReadCells(reader.ReadSubtree(), row, shared);
            }

            rows.Add(row);
        }

        return rows;
    }

    private static void ReadCells(XmlReader reader, List<string> row, List<string> shared)
    {
        using (reader)
        {
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "c")
                {
                    continue;
                }

                int column = reader.GetAttribute("r") is { Length: > 0 } reference
                    ? ColumnIndex(reference)
                    : row.Count;
                string type = reader.GetAttribute("t") ?? "n";
                string value = string.Empty;
                if (!reader.IsEmptyElement)
                {
                    using XmlReader cell = reader.ReadSubtree();
                    StringBuilder text = new();
                    while (cell.Read())
                    {
                        if (cell.NodeType == XmlNodeType.Element && cell.LocalName is "v" or "t")
                        {
                            text.Append(cell.ReadElementContentAsString());
                        }
                    }

                    value = text.ToString();
                }

                AddCell(row, column, value, type, shared);
            }
        }
    }

    private static void AddCell(List<string> row, int column, string raw, string type, List<string> shared)
    {
        if (column < 0 || column >= MaximumColumns)
        {
            return;
        }

        while (row.Count <= column)
        {
            row.Add(string.Empty);
        }

        row[column] = type switch
        {
            "s" => int.TryParse(raw, CultureInfo.InvariantCulture, out int index) && index >= 0 && index < shared.Count
                ? shared[index]
                : string.Empty,
            "b" => raw == "1" ? "TRUE" : "FALSE",
            _ => raw.Trim(),
        };
    }

    private static List<string> ReadSharedStrings(Parts parts, string path)
    {
        List<string> result = [];
        if (parts.Find(path) is not { } entry)
        {
            return result;
        }

        using Stream stream = entry.Open();
        using XmlReader reader = XmlReader.Create(stream, Settings(ignoreWhitespace: false));
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "si")
            {
                continue;
            }

            if (reader.IsEmptyElement)
            {
                result.Add(string.Empty);
                continue;
            }

            // One <si> may hold several <r><t>…</t></r> runs when the cell is formatted; they are one string.
            StringBuilder text = new();
            using (XmlReader item = reader.ReadSubtree())
            {
                while (item.Read())
                {
                    if (item.NodeType == XmlNodeType.Element && item.LocalName == "t")
                    {
                        text.Append(item.ReadElementContentAsString());
                    }
                }
            }

            result.Add(text.ToString());
        }

        return result;
    }

    private static (string Name, string RelationshipId) FirstSheet(Parts parts, string workbook)
    {
        ZipArchiveEntry entry = parts.Find(workbook)
            ?? throw new InvalidDataException($"Not an .xlsx workbook: {workbook} is missing");
        using Stream stream = entry.Open();
        using XmlReader reader = XmlReader.Create(stream, Settings(ignoreWhitespace: true));
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "sheet")
            {
                continue;
            }

            string name = reader.GetAttribute("name") ?? "Sheet1";
            string id = reader.GetAttribute("id", RelationshipsNamespace) ?? reader.GetAttribute("r:id") ?? string.Empty;
            return (name, id);
        }

        throw new InvalidDataException("The workbook has no sheets");
    }

    /// <summary>The workbook part, as the package's own relationships name it.</summary>
    private static string WorkbookPath(Parts parts)
    {
        foreach (Relationship link in ReadRelationships(parts, "_rels/.rels"))
        {
            if (link.Type.EndsWith("/officeDocument", StringComparison.Ordinal))
            {
                return ResolveTarget(string.Empty, link.Target);
            }
        }

        return DefaultWorkbook;
    }

    /// <summary>The sheet a <c>&lt;sheet r:id&gt;</c> points at; the first worksheet file when nothing says.</summary>
    private static string SheetPath(string workbook, IReadOnlyList<Relationship> links, string relationshipId)
    {
        foreach (Relationship link in links)
        {
            if (relationshipId.Length > 0 && string.Equals(link.Id, relationshipId, StringComparison.Ordinal))
            {
                return ResolveTarget(workbook, link.Target);
            }
        }

        return ResolveTarget(workbook, "worksheets/sheet1.xml");
    }

    /// <summary>The shared strings, where the workbook says they are; beside the workbook when it says nothing.</summary>
    private static string SharedStringsPath(string workbook, IReadOnlyList<Relationship> links)
    {
        foreach (Relationship link in links)
        {
            if (link.Type.EndsWith("/sharedStrings", StringComparison.Ordinal))
            {
                return ResolveTarget(workbook, link.Target);
            }
        }

        return ResolveTarget(workbook, "sharedStrings.xml");
    }

    /// <summary>The relationships part of a part: <c>xl/workbook.xml</c> → <c>xl/_rels/workbook.xml.rels</c>.</summary>
    private static string RelationshipsOf(string part)
    {
        int slash = part.LastIndexOf('/');
        return slash < 0
            ? "_rels/" + part + ".rels"
            : part[..(slash + 1)] + "_rels/" + part[(slash + 1)..] + ".rels";
    }

    /// <summary>Every internal relationship of one <c>.rels</c> part, in the order written; none when it is absent.</summary>
    private static List<Relationship> ReadRelationships(Parts parts, string path)
    {
        List<Relationship> links = [];
        if (parts.Find(path) is not { } entry)
        {
            return links;
        }

        using Stream stream = entry.Open();
        using XmlReader reader = XmlReader.Create(stream, Settings(ignoreWhitespace: true));
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element
                && reader.LocalName == "Relationship"
                && reader.GetAttribute("Id") is { Length: > 0 } id
                && reader.GetAttribute("Target") is { Length: > 0 } target
                && !string.Equals(reader.GetAttribute("TargetMode"), "External", StringComparison.Ordinal))
            {
                links.Add(new Relationship(id, reader.GetAttribute("Type") ?? string.Empty, target));
            }
        }

        return links;
    }

    /// <summary>One line of a <c>.rels</c> part: its id, what kind of part it points at, and where.</summary>
    private readonly record struct Relationship(string Id, string Type, string Target);

    /// <summary>
    /// The package's parts by name. OPC part names compare without case and a zip's entries do not, so a workbook
    /// that names its strings <c>SharedStrings.xml</c> is still read.
    /// </summary>
    private sealed class Parts
    {
        private readonly Dictionary<string, ZipArchiveEntry> _byName = new(StringComparer.OrdinalIgnoreCase);

        public Parts(ZipArchive zip)
        {
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                _byName.TryAdd(entry.FullName.Replace('\\', '/').TrimStart('/'), entry);
            }
        }

        public ZipArchiveEntry? Find(string name) => _byName.GetValueOrDefault(name);
    }
}
