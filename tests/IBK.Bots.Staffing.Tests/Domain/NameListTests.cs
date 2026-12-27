using IBK.Bots.Staffing.Domain;

namespace IBK.Bots.Staffing.Tests.Domain;

/// <summary>
/// The one rule of this module that is worth stating twice: a worker's name is never validated, looked up or
/// corrected (plan/14 §4, StaffTrackerBot's rule from the first day). What the list reader does is split, trim,
/// drop the empty and drop the repeated — and nothing else.
/// </summary>
public sealed class NameListTests
{
    [Fact]
    public void CommasSemicolonsAndNewLinesAllSeparatePeople()
    {
        IReadOnlyList<PersonName> people = NameList.Parse("Петренко П.,Іваненко І.; Коваль О.\nСидоренко\r\nБондар М.", out NameListProblem? problem);

        Assert.Null(problem);
        Assert.Equal(["Петренко П.", "Іваненко І.", "Коваль О.", "Сидоренко", "Бондар М."], people.Select(static person => person.Display));
    }

    [Fact]
    public void WhitespaceIsCollapsedAndNothingElseIsTouched()
    {
        PersonName person = Assert.Single(NameList.Parse("   Петренко    Петро\tІванович  ", out _));

        Assert.Equal("Петренко Петро Іванович", person.Display);
        Assert.Equal("ПЕТРЕНКО ПЕТРО ІВАНОВИЧ", person.Normalized);
        Assert.Equal("Петренко Петро Іванович", person.ToString());
    }

    /// <summary>The same man written twice, in two cases, is one man — but the spelling kept is the first one used.</summary>
    [Fact]
    public void ARepeatedNameIsOnePersonAndKeepsTheFirstSpelling()
    {
        IReadOnlyList<PersonName> people = NameList.Parse("Петро, ПЕТРО, петро, Іван", out NameListProblem? problem);

        Assert.Null(problem);
        Assert.Equal(["Петро", "Іван"], people.Select(static person => person.Display));
    }

    /// <summary>Nothing is "fixed": no initials expanded, no case corrected, no transliteration, no lookup.</summary>
    [Theory]
    [InlineData("петро")]
    [InlineData("ПЕТРО")]
    [InlineData("Petro")]
    [InlineData("П. Петренко")]
    [InlineData("Петро (новий)")]
    [InlineData("Ахмед")]
    [InlineData("дядя Вася")]
    public void AnyNameIsAcceptedExactlyAsWritten(string written) =>
        Assert.Equal(written, Assert.Single(NameList.Parse(written, out _)).Display);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(",,, ;;\n\n")]
    public void NothingButSeparatorsIsAnEmptyList(string? written)
    {
        Assert.Empty(NameList.Parse(written, out NameListProblem? problem));
        Assert.Equal(NameListProblem.Empty, problem);
    }

    [Fact]
    public void APastedDocumentIsRefusedRatherThanWritten()
    {
        string tooMany = string.Join(",", Enumerable.Range(0, NameList.MaximumPeople + 1).Select(static index => $"Людина {index}"));

        Assert.Empty(NameList.Parse(tooMany, out NameListProblem? problem));
        Assert.Equal(NameListProblem.TooMany, problem);

        string justEnough = string.Join(",", Enumerable.Range(0, NameList.MaximumPeople).Select(static index => $"Людина {index}"));
        Assert.Equal(NameList.MaximumPeople, NameList.Parse(justEnough, out _).Count);
    }

    [Fact]
    public void AnEntryLongerThanANameIsRefused()
    {
        Assert.Empty(NameList.Parse(new string('я', PersonName.MaximumLength + 1), out NameListProblem? problem));
        Assert.Equal(NameListProblem.TooLong, problem);
        Assert.Single(NameList.Parse(new string('я', PersonName.MaximumLength), out _));
    }

    [Fact]
    public void TheListIsWrittenBackTheWayForemenWriteIt()
    {
        IReadOnlyList<PersonName> people = NameList.Parse("Петро\nІван\nОлег", out _);

        Assert.Equal("Петро, Іван, Олег", NameList.Write(people));
        Assert.Equal(people.Select(static person => person.Display), NameList.Parse(NameList.Write(people), out _).Select(static person => person.Display));
    }

    [Fact]
    public void NothingButWhitespaceIsNobody() => Assert.Null(PersonName.From("  \t "));
}
