using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;

namespace IBK.Bots.Testing;

/// <summary>How the package of a test workbook is laid out.</summary>
public enum WorkbookLayout
{
    /// <summary>
    /// What Excel writes, reduced to what the reader needs: relative targets («worksheets/sheet1.xml»), no package
    /// relationships, every cell an inline string.
    /// </summary>
    Excel,

    /// <summary>
    /// What openpyxl, EPPlus and most libraries that export estimates write: <c>_rels/.rels</c> naming the workbook,
    /// absolute targets («/xl/worksheets/sheet1.xml»), the strings in a shared-strings part whose name differs in
    /// case from its relationship's target. Until 2026-09-28 the reader refused every such file.
    /// </summary>
    Library,
}

/// <summary>
/// The smallest <c>.xlsx</c> a test can send: one sheet, text cells, nothing else. It is what an estimate export
/// looks like to <c>XlsxRows</c> once the styling is ignored, and it is built here rather than by a library because
/// the reader under test is the one written for exactly this shape (plan/15 §5).
/// </summary>
public static class TestWorkbook
{
    /// <summary>A workbook whose first sheet holds <paramref name="rows"/>, every cell as text.</summary>
    public static byte[] Build(IReadOnlyList<IReadOnlyList<string>> rows, WorkbookLayout layout = WorkbookLayout.Excel)
    {
        ArgumentNullException.ThrowIfNull(rows);

        bool library = layout == WorkbookLayout.Library;
        List<string> shared = [];
        using MemoryStream buffer = new();
        using (ZipArchive zip = new(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(zip, "[Content_Types].xml", """
                <?xml version="1.0" encoding="UTF-8"?>
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Default Extension="xml" ContentType="application/xml"/>
                  <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                  <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                </Types>
                """);
            if (library)
            {
                Write(zip, "_rels/.rels", """
                    <?xml version="1.0" encoding="UTF-8"?>
                    <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                      <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
                    </Relationships>
                    """);
            }

            Write(zip, "xl/workbook.xml", """
                <?xml version="1.0" encoding="UTF-8"?>
                <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                  <sheets><sheet name="Відомість" sheetId="1" r:id="rId1"/></sheets>
                </workbook>
                """);
            Write(zip, "xl/_rels/workbook.xml.rels", library
                ? """
                  <?xml version="1.0" encoding="UTF-8"?>
                  <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                    <Relationship Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="/xl/worksheets/sheet1.xml" Id="rId1"/>
                    <Relationship Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/sharedStrings" Target="/xl/sharedStrings.xml" Id="rId2"/>
                  </Relationships>
                  """
                : """
                  <?xml version="1.0" encoding="UTF-8"?>
                  <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                    <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                  </Relationships>
                  """);

            StringBuilder sheet = new();
            sheet.Append("""<?xml version="1.0" encoding="UTF-8"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>""");
            for (int row = 0; row < rows.Count; row++)
            {
                sheet.Append(CultureInfo.InvariantCulture, $"<row r=\"{row + 1}\">");
                for (int column = 0; column < rows[row].Count; column++)
                {
                    string reference = ((char)('A' + column)).ToString() + (row + 1).ToString(CultureInfo.InvariantCulture);
                    if (library)
                    {
                        sheet.Append(CultureInfo.InvariantCulture, $"<c r=\"{reference}\" t=\"s\"><v>{shared.Count}</v></c>");
                        shared.Add(rows[row][column]);
                    }
                    else
                    {
                        sheet.Append(CultureInfo.InvariantCulture, $"<c r=\"{reference}\" t=\"inlineStr\"><is><t>{WebUtility.HtmlEncode(rows[row][column])}</t></is></c>");
                    }
                }

                sheet.Append("</row>");
            }

            sheet.Append("</sheetData></worksheet>");
            Write(zip, "xl/worksheets/sheet1.xml", sheet.ToString());

            if (library)
            {
                StringBuilder strings = new();
                strings.Append(CultureInfo.InvariantCulture, $"""<?xml version="1.0" encoding="UTF-8"?><sst xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" count="{shared.Count}" uniqueCount="{shared.Count}">""");
                foreach (string text in shared)
                {
                    strings.Append(CultureInfo.InvariantCulture, $"<si><t>{WebUtility.HtmlEncode(text)}</t></si>");
                }

                strings.Append("</sst>");
                Write(zip, "xl/SharedStrings.xml", strings.ToString());
            }
        }

        return buffer.ToArray();
    }

    /// <summary>The workbook written to a temporary file, for a transport that serves files by path.</summary>
    public static string Save(IReadOnlyList<IReadOnlyList<string>> rows, string directory, WorkbookLayout layout = WorkbookLayout.Excel) =>
        SaveBytes(Build(rows, layout), directory);

    /// <summary>Any bytes as an «.xlsx» file — how a test sends something that only pretends to be a workbook.</summary>
    public static string SaveBytes(byte[] content, string directory)
    {
        ArgumentNullException.ThrowIfNull(content);

        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".xlsx");
        File.WriteAllBytes(path, content);
        return path;
    }

    private static void Write(ZipArchive zip, string path, string content)
    {
        using StreamWriter writer = new(zip.CreateEntry(path).Open());
        writer.Write(content);
    }
}
