namespace IBK.Bots.Reporting.Tests;

/// <summary>
/// The font reader (plan/19 §1). Four tables are read and everything the PDF says about the font comes from them, so
/// what is checked here is that the numbers are the font's own and that every letter this system writes has a shape.
/// </summary>
public sealed class TrueTypeFontTests
{
    private static TrueTypeFont Font => TrueTypeFont.Embedded;

    [Fact]
    public void TheFontIsThereAndItsNumbersAreItsOwn()
    {
        Assert.Equal(2048, Font.UnitsPerEm);
        Assert.True(Font.GlyphCount > 2000, "Liberation Sans has thousands of glyphs");
        Assert.True(Font.Ascender > 0 && Font.Descender < 0, "a font is above and below its baseline");
        Assert.True(Font.MaxX > Font.MinX && Font.MaxY > Font.MinY);
        Assert.Equal(410_820, Font.Program.Length);
    }

    /// <summary>
    /// Every letter the interface is written in has a glyph — the Ukrainian alphabet with its four letters that
    /// Russian does not have, the Latin one, and the punctuation a report uses.
    /// </summary>
    [Fact]
    public void EveryLetterThisSystemWritesHasAShape()
    {
        const string alphabet =
            "абвгґдеєжзиіїйклмнопрстуфхцчшщьюя"
            + "АБВГҐДЕЄЖЗИІЇЙКЛМНОПРСТУФХЦЧШЩЬЮЯ"
            + "abcdefghijklmnopqrstuvwxyz0123456789"
            + "₴«»—–…№'\"()[]·:;,.?!+-/%";

        foreach (char letter in alphabet)
        {
            Assert.True(Font.Glyph(letter) != 0, $"no glyph for \"{letter}\" (U+{(int)letter:X4})");
        }
    }

    /// <summary>A character the font does not have is the undefined glyph, not an exception.</summary>
    [Fact]
    public void AnUnknownCharacterIsTheUndefinedGlyph() => Assert.Equal(0, Font.Glyph(0x1F600));

    /// <summary>
    /// Measuring is what every layout decision in the renderer is made of, so it has to behave like measuring: wider
    /// text is wider, a bigger size is proportionally bigger, and nothing is zero.
    /// </summary>
    [Fact]
    public void MeasuringBehavesLikeMeasuring()
    {
        double narrow = Font.Measure("Соняшник", 10);
        double wide = Font.Measure("Соняшник і Волошка", 10);

        Assert.True(narrow > 0);
        Assert.True(wide > narrow);
        Assert.Equal(narrow * 2, Font.Measure("Соняшник", 20), 3);
        Assert.Equal(0, Font.Measure(string.Empty, 10));
    }

    /// <summary>The widths a PDF asks for are in thousandths of the em square, whatever the font measures in.</summary>
    [Fact]
    public void WidthsAreConvertedToThePdfsOwnUnits()
    {
        ushort glyph = Font.Glyph('М');
        Assert.True(glyph != 0);

        int thousandths = Font.ToThousandths(Font.Width(glyph));
        Assert.InRange(thousandths, 300, 1200);
        Assert.Equal(1000, Font.ToThousandths(Font.UnitsPerEm));
    }

    /// <summary>A string becomes glyphs in the order it is read, one per character — including the ones outside the BMP.</summary>
    [Fact]
    public void AStringBecomesGlyphsInOrder()
    {
        IReadOnlyList<(ushort Glyph, int Codepoint)> glyphs = Font.Glyphs("Об'єкт");

        Assert.Equal(6, glyphs.Count);
        Assert.Equal(['О', 'б', '\'', 'є', 'к', 'т'], glyphs.Select(static pair => (char)pair.Codepoint));
        Assert.All(glyphs, static pair => Assert.True(pair.Glyph != 0));
    }
}
