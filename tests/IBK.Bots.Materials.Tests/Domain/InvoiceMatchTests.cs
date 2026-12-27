using IBK.Bots.Materials.Domain;

namespace IBK.Bots.Materials.Tests.Domain;

/// <summary>
/// The arithmetic of matching, with nothing else in the way (plan/16 §4). These are the rules the whole module rests
/// on: what counts as the same thing written differently, when a name is obvious enough not to ask about, and how
/// much of an order one delivery line answers.
/// </summary>
public sealed class InvoiceMatchTests
{
    [Theory]
    // The same thing, written as two people write it: nobody should ever be asked about these.
    [InlineData("Цемент М500", "цемент м-500")]
    [InlineData("ЦЕМЕНТ  М500  ", "цемент м500")]
    public void TheSameThingWrittenTwoWaysIsObvious(string document, string ordered)
    {
        double score = NameMatch.Similarity(NameMatch.Normalize(document), NameMatch.Normalize(ordered));
        Assert.True(score >= NameMatch.ObviousScore, Report(document, ordered, score));
    }

    [Theory]
    // A mark that disagrees is a different material, whatever the rest of the string says.
    [InlineData("Цемент М500", "Цемент М400")]
    [InlineData("Суміш М150", "Суміш М200")]
    [InlineData("Фарба червона", "Фарба біла")]
    public void ADifferentMarkOrColourIsNotTheSameThing(string document, string ordered)
    {
        double score = NameMatch.Similarity(NameMatch.Normalize(document), NameMatch.Normalize(ordered));
        Assert.True(score < NameMatch.ObviousScore, Report(document, ordered, score));
    }

    [Theory]
    // Alike enough to offer, not alike enough to decide alone — the shortlist's whole reason for existing. An
    // abbreviation lives here: no trigram will ever turn «Цем.» into «Цемент», which is why a name that is asked
    // about once is written into the dictionary and never asked about again.
    [InlineData("Арматура А500С д.12", "арматура а500с 12")]
    [InlineData("Цем. М-400 ПЦ", "цемент м400 пц")]
    [InlineData("Сух.суміш універсальна", "суміш будівельна")]
    public void SomethingInBetweenIsOfferedAndNotDecided(string document, string ordered)
    {
        double score = NameMatch.Similarity(NameMatch.Normalize(document), NameMatch.Normalize(ordered));
        Assert.InRange(score, NameMatch.CandidateFloor, NameMatch.ObviousScore);
    }

    [Fact]
    public void NormalizingIsIdempotentAndCaseBlind()
    {
        string once = NameMatch.Normalize("  Цемент   М-500,  ПЦ II/А-Ш ");
        Assert.Equal(once, NameMatch.Normalize(once));
        Assert.Equal(once, NameMatch.Normalize(once.ToUpperInvariant()));
    }

    [Fact]
    public void ADifferentUnitMakesAGoodNameLessSure()
    {
        double asIs = NameMatch.AdjustForUnit(0.95, "мішок", "мішок");
        double different = NameMatch.AdjustForUnit(0.95, "т", "мішок");
        Assert.True(different < asIs, $"{different.ToString(System.Globalization.CultureInfo.InvariantCulture)} should be below {asIs.ToString(System.Globalization.CultureInfo.InvariantCulture)}");

        // A unit nobody wrote is not evidence either way.
        Assert.Equal(asIs, NameMatch.AdjustForUnit(0.95, null, "мішок"));
    }

    [Fact]
    public void AShortlistIsAtMostFiveAndBestFirst()
    {
        (long, string, string, string)[] sheet =
        [
            (1, "1", "Цемент М500", "мішок"),
            (2, "2", "Цемент М400", "мішок"),
            (3, "3", "Пісок річковий", "т"),
            (4, "4", "Щебінь 5-20", "т"),
            (5, "5", "Арматура А500С 12", "т"),
            (6, "6", "Арматура А500С 14", "т"),
            (7, "7", "Цегла червона", "шт"),
        ];

        IReadOnlyList<MatchCandidate> shortlist = InvoiceMatch.Shortlist("Цемент М-500", "мішок", sheet, []);
        Assert.InRange(shortlist.Count, 1, InvoiceMatch.ShortlistSize);
        Assert.Equal("Цемент М500", shortlist[0].Name);
        Assert.True(shortlist.Zip(shortlist.Skip(1)).All(static pair => pair.First.Score >= pair.Second.Score));
    }

    [Fact]
    public void ObviousMeansBothHighEnoughAndClearOfTheNextOne()
    {
        // One candidate that is nearly perfect and nothing close to it: nobody needs asking.
        Assert.True(InvoiceMatch.IsObvious(
        [
            new MatchCandidate("a", "1", 1, null, "Цемент М500", "мішок", 0.97),
            new MatchCandidate("b", "2", 2, null, "Пісок", "т", 0.30),
        ]));

        // Two that are equally plausible: exactly the case a person has to settle.
        Assert.False(InvoiceMatch.IsObvious(
        [
            new MatchCandidate("a", "1", 1, null, "Цемент М500", "мішок", 0.93),
            new MatchCandidate("b", "2", 2, null, "Цемент М400", "мішок", 0.92),
        ]));

        Assert.False(InvoiceMatch.IsObvious([]));
    }

    [Theory]
    // Delivered, outstanding → surplus, shortage.
    [InlineData(10, 10, 0, 0)]
    [InlineData(8, 10, 0, 2)]
    [InlineData(12, 10, 2, 0)]
    [InlineData(10, 0, 10, 0)]
    public void ComparingSaysWhatIsMissingAndWhatIsOver(double delivered, double owed, double surplus, double shortage)
    {
        (decimal over, decimal missing) = InvoiceMatch.Compare((decimal)delivered, (decimal)owed);
        Assert.Equal((decimal)surplus, over);
        Assert.Equal((decimal)shortage, missing);
    }

    [Fact]
    public void AQuantityWithinToleranceIsNeitherShortNorOver()
    {
        (decimal surplus, decimal shortage) = InvoiceMatch.Compare(10.0001m, 10m);
        Assert.Equal(0, surplus);
        Assert.Equal(0, shortage);
    }

    [Fact]
    public void FifoTakesTheOldestOpenLineAndThenTheNext()
    {
        DateTimeOffset early = new(2026, 9, 1, 8, 0, 0, TimeSpan.Zero);
        OpenRequestItem[] open =
        [
            new(11, 1, "1", 100, "Цемент М500", "мішок", 10, early),
            new(22, 2, "1", 100, "Цемент М500", "мішок", 5, early.AddDays(3)),
        ];

        Dictionary<long, decimal> claimed = [];
        OpenRequestItem? first = InvoiceMatch.NextOpen(open, "1", 100, null, claimed);
        Assert.Equal(11, first!.Id);

        // Once the first is fully claimed the next delivery line goes to the one after it.
        claimed[11] = 10;
        OpenRequestItem? second = InvoiceMatch.NextOpen(open, "1", 100, null, claimed);
        Assert.Equal(22, second!.Id);

        // And when every open line is claimed, the oldest takes the surplus: the material did arrive, and
        // somebody did order it — a question would help nobody.
        claimed[22] = 5;
        Assert.Equal(11, InvoiceMatch.NextOpen(open, "1", 100, null, claimed)!.Id);

        // A position nobody ordered at all is a different matter, and there is nothing to bind to.
        Assert.Null(InvoiceMatch.NextOpen(open, "9", 900, null, claimed));
    }

    private static string Report(string document, string ordered, double score) =>
        $"«{document}» vs «{ordered}» = {score.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)}";
}
