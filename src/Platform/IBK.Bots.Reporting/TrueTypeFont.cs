using System.Buffers.Binary;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace IBK.Bots.Reporting;

/// <summary>
/// As much of a TrueType file as drawing a table needs (plan/19 §1): which glyph each character is, how wide each
/// glyph is, and the handful of numbers a PDF font descriptor asks for. It reads four tables and ignores the rest —
/// a renderer does not need outlines, because the font program itself is embedded and the reader draws them.
/// <para>
/// Everything is read once, from a resource inside this assembly, and the result is immutable: a font is a lookup
/// table, and the whole point of embedding one is that it is the same everywhere.
/// </para>
/// </summary>
public sealed class TrueTypeFont
{
    /// <summary>The name the PDF calls it; it has to be a valid PostScript name, so no spaces.</summary>
    public const string BaseFont = "LiberationSans";

    private const string ResourceName = "IBK.Bots.Reporting.Fonts.LiberationSans-Regular.ttf";

    private readonly Dictionary<int, ushort> _glyphs = [];
    private readonly ushort[] _widths;

    private TrueTypeFont(byte[] program)
    {
        Program = program;

        ReadOnlySpan<byte> file = program;
        Dictionary<string, (int Offset, int Length)> tables = ReadTableDirectory(file);

        (int headOffset, _) = Required(tables, "head");
        UnitsPerEm = ReadUInt16(file, headOffset + 18);
        MinX = ReadInt16(file, headOffset + 36);
        MinY = ReadInt16(file, headOffset + 38);
        MaxX = ReadInt16(file, headOffset + 40);
        MaxY = ReadInt16(file, headOffset + 42);

        (int hheaOffset, _) = Required(tables, "hhea");
        Ascender = ReadInt16(file, hheaOffset + 4);
        Descender = ReadInt16(file, hheaOffset + 6);
        int metrics = ReadUInt16(file, hheaOffset + 34);

        (int maxpOffset, _) = Required(tables, "maxp");
        GlyphCount = ReadUInt16(file, maxpOffset + 4);

        (int hmtxOffset, _) = Required(tables, "hmtx");
        _widths = ReadWidths(file, hmtxOffset, metrics, GlyphCount);

        (int cmapOffset, _) = Required(tables, "cmap");
        ReadCharacterMap(file, cmapOffset);

        CapHeight = tables.TryGetValue("OS/2", out (int Offset, int Length) os2) && os2.Length >= 90
            ? ReadInt16(file, os2.Offset + 88)
            : (short)(Ascender * 0.7);
    }

    /// <summary>The font file itself, for the PDF's <c>FontFile2</c> stream.</summary>
    public byte[] Program { get; }

    public ushort UnitsPerEm { get; }

    public ushort GlyphCount { get; }

    public short Ascender { get; }

    public short Descender { get; }

    public short CapHeight { get; }

    public short MinX { get; }

    public short MinY { get; }

    public short MaxX { get; }

    public short MaxY { get; }

    /// <summary>The one instance; a font file is read once per process and never changes.</summary>
    public static TrueTypeFont Embedded { get; } = Load();

    /// <summary>The glyph this character is drawn with; 0 (<c>.notdef</c>) when the font has none.</summary>
    public ushort Glyph(int codepoint) => _glyphs.GetValueOrDefault(codepoint, (ushort)0);

    /// <summary>The glyph's advance, in the font's own units.</summary>
    public ushort Width(ushort glyph) => glyph < _widths.Length ? _widths[glyph] : _widths.Length > 0 ? _widths[0] : (ushort)0;

    /// <summary>
    /// How wide this text is at this size, in points. Everything the renderer decides about a table — the column
    /// widths, where a value has to be cut short — is this measurement and nothing else.
    /// </summary>
    public double Measure(string text, double size)
    {
        ArgumentNullException.ThrowIfNull(text);

        int units = 0;
        foreach (Rune rune in Runes(text))
        {
            units += Width(Glyph(rune.Value));
        }

        return units * size / UnitsPerEm;
    }

    /// <summary>The glyph ids of a string, in order — what an <c>Identity-H</c> text-showing operator takes.</summary>
    public IReadOnlyList<(ushort Glyph, int Codepoint)> Glyphs(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return [.. Runes(text).Select(rune => (Glyph(rune.Value), rune.Value))];
    }

    /// <summary>The codepoints of a string, surrogate pairs counted once.</summary>
    private static IEnumerable<Rune> Runes(string text)
    {
        foreach (Rune rune in text.EnumerateRunes())
        {
            yield return rune;
        }
    }

    private static TrueTypeFont Load()
    {
        using Stream? stream = typeof(TrueTypeFont).GetTypeInfo().Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The embedded font \"{ResourceName}\" is missing from this assembly.");
        using MemoryStream buffer = new();
        stream.CopyTo(buffer);
        return new TrueTypeFont(buffer.ToArray());
    }

    private static Dictionary<string, (int Offset, int Length)> ReadTableDirectory(ReadOnlySpan<byte> file)
    {
        int count = ReadUInt16(file, 4);
        Dictionary<string, (int, int)> tables = new(count, StringComparer.Ordinal);
        for (int index = 0; index < count; index++)
        {
            int entry = 12 + (index * 16);
            string tag = System.Text.Encoding.ASCII.GetString(file.Slice(entry, 4));
            tables[tag] = ((int)ReadUInt32(file, entry + 8), (int)ReadUInt32(file, entry + 12));
        }

        return tables;
    }

    private static (int Offset, int Length) Required(Dictionary<string, (int Offset, int Length)> tables, string tag) =>
        tables.TryGetValue(tag, out (int Offset, int Length) table)
            ? table
            : throw new InvalidOperationException($"The embedded font has no \"{tag}\" table.");

    /// <summary>
    /// <c>hmtx</c> lists the first <paramref name="metrics"/> glyphs with their own advance; every glyph after that
    /// shares the last one, which is how a monospaced tail is stored in a few bytes.
    /// </summary>
    private static ushort[] ReadWidths(ReadOnlySpan<byte> file, int offset, int metrics, int glyphs)
    {
        ushort[] widths = new ushort[glyphs];
        ushort last = 0;
        for (int index = 0; index < glyphs; index++)
        {
            if (index < metrics)
            {
                last = ReadUInt16(file, offset + (index * 4));
            }

            widths[index] = last;
        }

        return widths;
    }

    /// <summary>
    /// The character map. Two subtable formats matter and both are here: format 4, which every font has and which
    /// covers everything below U+FFFF, and format 12, which covers the rest. Anything else is ignored, because a
    /// font that offered only those would not be one this renderer could use anyway.
    /// </summary>
    private void ReadCharacterMap(ReadOnlySpan<byte> file, int cmap)
    {
        int count = ReadUInt16(file, cmap + 2);
        int best = -1;
        int bestScore = -1;
        for (int index = 0; index < count; index++)
        {
            int record = cmap + 4 + (index * 8);
            int platform = ReadUInt16(file, record);
            int encoding = ReadUInt16(file, record + 2);
            int offset = cmap + (int)ReadUInt32(file, record + 4);
            int format = ReadUInt16(file, offset);

            // Unicode full repertoire beats Unicode BMP beats Windows BMP; anything else is a fallback.
            int score = (platform, encoding, format) switch
            {
                (3, 10, 12) or (0, 4, 12) or (0, 6, 12) => 40,
                (3, 1, 4) or (0, 3, 4) => 30,
                (0, _, 4) => 20,
                (_, _, 4 or 12) => 10,
                _ => -1,
            };

            if (score > bestScore)
            {
                bestScore = score;
                best = offset;
            }
        }

        if (best < 0)
        {
            throw new InvalidOperationException("The embedded font has no character map this renderer can read.");
        }

        switch (ReadUInt16(file, best))
        {
            case 4:
                ReadFormat4(file, best);
                break;
            case 12:
                ReadFormat12(file, best);
                break;
            default:
                throw new InvalidOperationException("The embedded font's character map is of an unsupported format.");
        }
    }

    private void ReadFormat4(ReadOnlySpan<byte> file, int table)
    {
        int segments = ReadUInt16(file, table + 6) / 2;
        int ends = table + 14;
        int starts = ends + (segments * 2) + 2;
        int deltas = starts + (segments * 2);
        int ranges = deltas + (segments * 2);

        for (int segment = 0; segment < segments; segment++)
        {
            int end = ReadUInt16(file, ends + (segment * 2));
            int start = ReadUInt16(file, starts + (segment * 2));
            short delta = ReadInt16(file, deltas + (segment * 2));
            int rangeOffset = ReadUInt16(file, ranges + (segment * 2));
            if (start > end)
            {
                continue;
            }

            for (int character = start; character <= end && character != 0xFFFF; character++)
            {
                ushort glyph;
                if (rangeOffset == 0)
                {
                    glyph = (ushort)((character + delta) & 0xFFFF);
                }
                else
                {
                    int at = ranges + (segment * 2) + rangeOffset + ((character - start) * 2);
                    if (at + 1 >= file.Length)
                    {
                        continue;
                    }

                    glyph = ReadUInt16(file, at);
                    if (glyph != 0)
                    {
                        glyph = (ushort)((glyph + delta) & 0xFFFF);
                    }
                }

                if (glyph != 0)
                {
                    _glyphs[character] = glyph;
                }
            }
        }
    }

    private void ReadFormat12(ReadOnlySpan<byte> file, int table)
    {
        int groups = (int)ReadUInt32(file, table + 12);
        for (int group = 0; group < groups; group++)
        {
            int at = table + 16 + (group * 12);
            uint start = ReadUInt32(file, at);
            uint end = ReadUInt32(file, at + 4);
            uint glyph = ReadUInt32(file, at + 8);
            for (uint character = start; character <= end && character - start < 0x10000; character++)
            {
                _glyphs[(int)character] = (ushort)(glyph + (character - start));
            }
        }
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> file, int offset) => BinaryPrimitives.ReadUInt16BigEndian(file[offset..]);

    private static short ReadInt16(ReadOnlySpan<byte> file, int offset) => BinaryPrimitives.ReadInt16BigEndian(file[offset..]);

    private static uint ReadUInt32(ReadOnlySpan<byte> file, int offset) => BinaryPrimitives.ReadUInt32BigEndian(file[offset..]);

    /// <summary>A number in a PDF's own units — thousandths of the em square.</summary>
    public int ToThousandths(int units) => (int)Math.Round(units * 1000.0 / UnitsPerEm, MidpointRounding.AwayFromZero);

    /// <summary>The same, as the text a PDF dictionary carries.</summary>
    public string Thousandths(int units) => ToThousandths(units).ToString(CultureInfo.InvariantCulture);
}
