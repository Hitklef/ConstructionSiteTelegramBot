using System.Text.RegularExpressions;
using IBK.Bots.Core.MasterData;

namespace IBK.Bots.Core.Tests.MasterData;

/// <summary>
/// The code of an object ends up in request numbers (<c>SON-00045</c>, part 16) and in a column with a check
/// constraint, so whatever the sheet or the admin names a site, the generated code must be accepted by the database
/// and readable. The import makes a long placeholder; the panel's new-object form makes the short one people write.
/// </summary>
public sealed partial class ObjectCodeTests
{
    [Theory]
    [InlineData("Соняшник", "SONIASHNYK")]
    [InlineData("Волошка", "VOLOSHKA")]
    [InlineData("ЖК Щасливий", "ZHKSHCHASLYV")]
    [InlineData("Office 12", "OFFICE12")]
    [InlineData("вул. Лесі Українки, 4", "VULLESIUKRAI")]
    public void TheNameBecomesAReadableCode(string name, string expected) =>
        Assert.Equal(expected, ObjectCode.FromName(name));

    [Theory]
    [InlineData("Соняшник")]
    [InlineData("ЖК «Щасливий» — 2 черга")]
    [InlineData("12")]
    [InlineData("!!!")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("澳門")]
    public void EveryCodeIsOneTheColumnAccepts(string name)
    {
        string code = ObjectCode.FromName(name);

        Assert.Matches(Allowed(), code);
        Assert.InRange(code.Length, 1, ObjectCode.MaxLength);
        Assert.Matches(Allowed(), ObjectCode.WithSuffix(code, 2));
        Assert.InRange(ObjectCode.WithSuffix(code, 999).Length, 1, ObjectCode.MaxLength);
    }

    /// <summary>The transliteration table is two parallel lists; a letter added to one and not the other shifts it all.</summary>
    [Fact]
    public void TheTransliterationTableIsComplete()
    {
        Assert.Equal(ObjectCode.TableSize.Letters, ObjectCode.TableSize.Romanisations);
        Assert.Equal("SHCH", ObjectCode.Transliterate('щ'));
        Assert.Equal(string.Empty, ObjectCode.Transliterate('ь'));
        Assert.Null(ObjectCode.Transliterate('x'));
    }

    [Fact]
    public void TheSuffixKeepsTheCodeWithinTheColumn()
    {
        string root = ObjectCode.FromName("Соняшник");

        Assert.Equal("SONIASHNYK-2", ObjectCode.WithSuffix(root, 2));
        Assert.Equal(ObjectCode.MaxLength, ObjectCode.WithSuffix("ABCDEFGHIJKLMNOP", 12).Length);
    }

    /// <summary>The panel asks for the name only (owner's request 2026-09-28) and makes the three letters people use.</summary>
    [Theory]
    [InlineData("Соняшник", "SON")]
    [InlineData("Липки", "LYP")]
    [InlineData("Щасливий", "SHC")]
    [InlineData("ЖК Сонячний", "ZHK")]
    [InlineData("12 квартал", "12K")]
    [InlineData("—", "OBJ")]
    public void ThePanelsCodeIsShort(string name, string expected) =>
        Assert.Equal(expected, ObjectCode.FromName(name, ObjectCode.ShortRootLength));

    /// <summary>A taken code gets the next free suffix, the same way for the import and the panel.</summary>
    [Fact]
    public void TheFirstFreeCodeIsTaken()
    {
        HashSet<string> taken = new(StringComparer.Ordinal) { "SON", "SON-2" };

        Assert.Equal("SON-3", ObjectCode.Free("Соняшник", taken.Contains, ObjectCode.ShortRootLength));
        Assert.Equal("LYP", ObjectCode.Free("Липки", taken.Contains, ObjectCode.ShortRootLength));
        Assert.Equal("SONIASHNYK", ObjectCode.Free("Соняшник", taken.Contains));
        Assert.Null(ObjectCode.Free("Соняшник", static _ => true, ObjectCode.ShortRootLength));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(ObjectCode.MaxLength + 1)]
    public void ARootOutsideTheColumnIsRefused(int rootLength) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ObjectCode.FromName("Соняшник", rootLength));

    /// <summary>The database constraint of <c>core.objects.code</c>, as the migration writes it.</summary>
    [GeneratedRegex("^[A-Z0-9][A-Z0-9_-]*$")]
    private static partial Regex Allowed();
}
