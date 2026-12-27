using IBK.Bots.Core.Conversation;

namespace IBK.Bots.Core.Tests.Conversation;

/// <summary>
/// What typed text becomes before a step reads it (SECURITY §4): one spelling, no invisible characters — and nothing
/// a person can see taken away. Until 2026-10-02 the cleaner walked chars, so every emoji and every character outside
/// the Basic Multilingual Plane was two surrogates and was dropped: «Петренко 👷» became «Петренко».
/// </summary>
public sealed class InputReaderTests
{
    [Theory]
    [InlineData("Петренко 👷", "Петренко 👷")]
    [InlineData("𝕮ement 𝟏𝟐", "𝕮ement 𝟏𝟐")]
    [InlineData("  цемент\u200B 1850 ", "цемент 1850")]
    [InlineData("два\u0000 мішки\u0007", "два мішки")]
    [InlineData("перший\nдругий\tтретій", "перший\nдругий\tтретій")]
    [InlineData("\u202Eкаток", "каток")]
    public void VisibleCharactersStayAndInvisibleOnesGo(string typed, string expected) =>
        Assert.Equal(expected, InputReader.Clean(typed));

    [Fact]
    public void ALoneSurrogateIsNotTextAndIsDropped()
    {
        Assert.Equal("ім'я", InputReader.Clean("ім'я\uD83D"));
        Assert.Equal("ім'я 👷 цемент", InputReader.Clean("\uDC00ім'я 👷\uD83D цемент\uDE00"));
    }

    [Fact]
    public void TwoSpellingsOfOneNameBecomeOne() =>
        Assert.Equal("Андрій", InputReader.Clean("Андрі\u0438\u0306"));
}
