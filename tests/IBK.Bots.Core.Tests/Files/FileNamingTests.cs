using IBK.Bots.Core.Files;

namespace IBK.Bots.Core.Tests.Files;

/// <summary>The names of plan/12 §4, and what sanitising does to what a module hands over.</summary>
public sealed class FileNamingTests
{
    [Theory]
    [InlineData("exp-000123", 1, "image/jpeg", "2026-09-11_exp-000123_p1.jpg")]
    [InlineData("РН-4512_Будпостач", 1, "image/jpeg", "2026-09-11_РН-4512_Будпостач_p1.jpg")]
    [InlineData("expenses-monthly", 0, "application/pdf", "2026-09-11_expenses-monthly.pdf")]
    [InlineData("  a/b\\c:d*e?f\"g<h>i|j  ", 2, "image/png", "2026-09-11_a-b-c-d-e-f-g-h-i-j_p2.png")]
    [InlineData("", 1, "image/webp", "2026-09-11_file_p1.webp")]
    [InlineData("two   words\tand\ncontrol", 1, "image/heic", "2026-09-11_two words-and-control_p1.heic")]
    [InlineData("x", 1, "application/x-unknown", "2026-09-11_x_p1.bin")]
    public void TheDriveNameIsDateSubjectPageAndExtension(string subject, int page, string mime, string expected) =>
        Assert.Equal(expected, FileNaming.DriveName(new DateOnly(2026, 9, 11), subject, page, mime));

    [Fact]
    public void ALongSubjectIsCutSoTheNameStaysUnderTheLimit()
    {
        string name = FileNaming.DriveName(new DateOnly(2026, 9, 11), new string('я', 300), 1, "image/jpeg");

        Assert.True(name.Length <= FileNaming.MaxNameLength, name);
        Assert.EndsWith("_p1.jpg", name, StringComparison.Ordinal);
        Assert.StartsWith("2026-09-11_" + new string('я', FileNaming.MaxSubjectLength), name, StringComparison.Ordinal);
    }

    [Fact]
    public void TheBufferNameIsTelegramsIdAndTheMediaTypesExtension()
    {
        Assert.Equal("AQADunique1.jpg", FileNaming.BufferName("AQADunique1", "image/jpeg"));
        Assert.Equal("a-b.pdf", FileNaming.BufferName("a/b", "application/pdf"));

        string anonymous = FileNaming.BufferName(null, "image/png");
        Assert.EndsWith(".png", anonymous, StringComparison.Ordinal);
        Assert.Equal(32 + 4, anonymous.Length);
        Assert.NotEqual(anonymous, FileNaming.BufferName(null, "image/png"));
    }

    [Fact]
    public void FoldersAreMonthAndObject()
    {
        Assert.Equal("2026-09", FileNaming.MonthFolder(new DateOnly(2026, 9, 1)));
        Assert.Equal("SON — Сонячний", FileNaming.ObjectFolder("SON", "Сонячний"));
        Assert.Equal("SON — a-b", FileNaming.ObjectFolder("SON", "a/b"));
    }
}
