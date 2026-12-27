using IBK.Bots.Materials.Domain;

namespace IBK.Bots.Materials.Tests.Domain;

/// <summary>
/// What a foreman writes, read without asking anybody (plan/15 §4). The cases
/// come from what foremen actually type: numbers with quantities, a comma that is a decimal point, a full stop that
/// ends a position (the owner's format of 2026-10-22: «1 10. 11 20. 6 1,5. 2 2»), names with numbers in them, and
/// the two things nobody could have meant.
/// </summary>
public sealed class RequestTextTests
{
    [Fact]
    public void NumberedPairsAndWordsInOneMessage()
    {
        IReadOnlyList<RequestLine> lines = RequestText.Parse("12 50. 15 200. скотч армований 10 шт");

        Assert.Equal(3, lines.Count);
        Assert.Equal(("12", 50m), (lines[0].PosNo, lines[0].Qty));
        Assert.Equal(("15", 200m), (lines[1].PosNo, lines[1].Qty));
        Assert.Equal(RequestLineKind.Written, lines[2].Kind);
        Assert.Equal("скотч армований 10 шт", lines[2].Text);
    }

    [Theory]
    [InlineData("12 3,5", "12", 3.5)]
    [InlineData("12 3.5", "12", 3.5)]
    [InlineData("47-3 8", "47-3", 8)]
    [InlineData("1.1 50", "1.1", 50)]
    [InlineData("2.3.1 4", "2.3.1", 4)]
    [InlineData("  7   12  ", "7", 12)]
    public void AQuantityIsWrittenTheWayPeopleWriteOne(string written, string posNo, double qty)
    {
        RequestLine line = Assert.Single(RequestText.Parse(written));

        Assert.Equal(RequestLineKind.Numbered, line.Kind);
        Assert.Equal((posNo, (decimal)qty), (line.PosNo, line.Qty));
    }

    /// <summary>
    /// A full stop before a space (or at the end) ends a position; inside a token it is a sub-number or a decimal
    /// point. A comma is only ever a decimal point: until 2026-10-22 it also ended a position, and «12 50,15 200»
    /// typed without a space read as one quantity.
    /// </summary>
    [Fact]
    public void AFullStopBeforeASpaceEndsALineAndACommaIsOnlyADecimalPoint()
    {
        Assert.Single(RequestText.Parse("12 3,5"));
        Assert.Equal(2, RequestText.Parse("12 3. 15 4").Count);
        Assert.Equal(3, RequestText.Parse("12 3\n15 4\r\n7 1").Count);
        Assert.Equal(2, RequestText.Parse("12 3; 15 4").Count);

        IReadOnlyList<RequestLine> owners = RequestText.Parse("1 10. 11 20. 6 1,5. 2 2.");
        Assert.Equal([("1", 10m), ("11", 20m), ("6", 1.5m), ("2", 2m)], owners.Select(static line => (line.PosNo, line.Qty)));

        // The sheet's sub-numbers and a decimal point keep their full stop; a unit's own full stop still ends the line.
        Assert.Equal(("1.1", 50m), RequestText.Parse("1.1 50").Select(static line => (line.PosNo, line.Qty)).Single());
        Assert.Equal(("12", 3.5m), RequestText.Parse("12 3.5").Select(static line => (line.PosNo, line.Qty)).Single());
        Assert.Equal(2, RequestText.Parse("скотч 10 шт. цемент 5 мішків").Count);

        // Two positions glued with a comma and no space are one line of words now — the comma is no separator.
        RequestLine glued = Assert.Single(RequestText.Parse("12 50,15 200"));
        Assert.Equal(RequestLineKind.Written, glued.Kind);
    }

    [Theory]
    [InlineData("цемент 2 мішки")]
    [InlineData("12 50 200")]
    [InlineData("1..1 50")]
    [InlineData("1.-1 50")]
    [InlineData("дошка")]
    [InlineData("a 5")]
    public void AnythingThatIsNotAPairIsWords(string written) =>
        Assert.Equal(RequestLineKind.Written, Assert.Single(RequestText.Parse(written)).Kind);

    [Fact]
    public void TheSameNumberTwiceIsFlaggedAndKept()
    {
        IReadOnlyList<RequestLine> lines = RequestText.Parse("12 50. 12 20");

        Assert.Equal(2, lines.Count);
        Assert.Equal(RequestLineProblem.None, lines[0].Problem);
        Assert.True(lines[1].Problem.HasFlag(RequestLineProblem.Duplicate));
    }

    [Theory]
    [InlineData("12 0")]
    [InlineData("12 2000000")]
    public void AQuantityNobodyMeansIsFlagged(string written) =>
        Assert.True(Assert.Single(RequestText.Parse(written)).Problem.HasFlag(RequestLineProblem.Quantity));

    [Fact]
    public void NothingWrittenIsNoLines()
    {
        Assert.Empty(RequestText.Parse(null));
        Assert.Empty(RequestText.Parse("   "));
        Assert.Empty(RequestText.Parse(",,, ;;"));
    }

    [Theory]
    [InlineData("скотч армований 10 шт", "Скотч армований", 10, "шт")]
    [InlineData("пісок 3 т", "Пісок", 3, "т")]
    [InlineData("профіль 60х27 12 шт", "Профіль 60х27", 12, "шт")]
    [InlineData("дошка 25", "Дошка", 25, null)]
    [InlineData("щось незрозуміле", "Щось незрозуміле", 0, null)]
    public void ATailIsReadAsNameQuantityUnit(string written, string name, double qty, string? unit)
    {
        (string readName, decimal readQty, string? readUnit) = RequestText.ReadWritten(written);

        Assert.Equal((name, (decimal)qty, unit), (readName, readQty, readUnit));
    }

    /// <summary>
    /// A unit the way a foreman writes one: plurals, Russian forms, an abbreviation with its dot, a quantity glued to
    /// it, the quantity first. Until 2026-09-28 «цемент 5 мішки» had no quantity at all, because only «мішок» was one.
    /// </summary>
    [Theory]
    [InlineData("цемент 5 мішки", "Цемент", 5, "мішок")]
    [InlineData("цемент 10 мішків", "Цемент", 10, "мішок")]
    [InlineData("цемент 3 мешка", "Цемент", 3, "мішок")]
    [InlineData("скотч 10 шт.", "Скотч", 10, "шт")]
    [InlineData("скотч 10 штук", "Скотч", 10, "шт")]
    [InlineData("скотч 10шт", "Скотч", 10, "шт")]
    [InlineData("пісок 0,5т", "Пісок", 0.5, "т")]
    [InlineData("пісок 3 тонни", "Пісок", 3, "т")]
    [InlineData("бетон 2 куби", "Бетон", 2, "м3")]
    [InlineData("гіпсокартон 12 листів", "Гіпсокартон", 12, "лист")]
    [InlineData("фарба 2 відра", "Фарба", 2, "відро")]
    [InlineData("5 мішків цементу", "Цементу", 5, "мішок")]
    [InlineData("10шт скотч армований", "Скотч армований", 10, "шт")]
    [InlineData("профіль 60х27 12 шт", "Профіль 60х27", 12, "шт")]
    public void AUnitIsReadHoweverItIsWritten(string written, string name, double qty, string unit)
    {
        (string readName, decimal readQty, string? readUnit) = RequestText.ReadWritten(written);

        Assert.Equal((name, (decimal)qty, unit), (readName, readQty, readUnit));
    }

    /// <summary>
    /// «12 50 шт» is position 12, fifty of them, counted in pieces — and the sheet checks the pieces. Until
    /// 2026-09-28 a third token made the line words, and the request got an off-sheet line called «12».
    /// </summary>
    [Theory]
    [InlineData("12 50 шт", "12", 50, "шт")]
    [InlineData("12 50шт", "12", 50, "шт")]
    [InlineData("6 0,5 т", "6", 0.5, "т")]
    [InlineData("6 500 кг", "6", 500, "кг")]
    public void ANumberedPairMayCarryItsUnit(string written, string posNo, double qty, string unit)
    {
        RequestLine line = Assert.Single(RequestText.Parse(written));

        Assert.Equal(RequestLineKind.Numbered, line.Kind);
        Assert.Equal((posNo, (decimal)qty, unit), (line.PosNo, line.Qty, line.Unit));
    }

    [Fact]
    public void APairWithoutAUnitLeavesTheUnitToTheSheet() =>
        Assert.Null(Assert.Single(RequestText.Parse("12 50")).Unit);

    [Theory]
    [InlineData("т", "т", true)]
    [InlineData("тонн", "т", true)]
    [InlineData("шт.", "шт", true)]
    [InlineData("м²", "м2", true)]
    [InlineData("мішок", "Мішок", true)]
    [InlineData("тн", "т.", true)]
    [InlineData("кг", "т", false)]
    [InlineData("шт", "компл", false)]
    public void TwoUnitsAreTheSameWhenTheyCountTheSameThing(string written, string sheet, bool same) =>
        Assert.Equal(same, RequestText.SameUnit(written, sheet));

    [Fact]
    public void AMessageIsCappedRatherThanRefused() =>
        Assert.Equal(RequestText.MaximumLines, RequestText.Parse(string.Join(";", Enumerable.Range(1, 200).Select(index => $"{index} 1"))).Count);

    /// <summary>
    /// The units the picker's form offers (2026-10-26) are units the reader knows, spelled as it spells them — so a
    /// line the page sends back («скотч армований 10 мішок») reads to the same unit the person chose.
    /// </summary>
    [Fact]
    public void EveryPickerUnitIsOneTheReaderKnows()
    {
        Assert.Equal("шт", RequestText.PickerUnits[0]);
        Assert.Equal(RequestText.PickerUnits.Count, RequestText.PickerUnits.Distinct(StringComparer.Ordinal).Count());
        Assert.All(RequestText.PickerUnits, unit => Assert.Equal(unit, RequestText.Unit(unit)));
        Assert.All(RequestText.PickerUnits, unit => Assert.Equal(("Скотч армований", 10m, unit), RequestText.ReadWritten("скотч армований 10 " + unit)));
    }
}
