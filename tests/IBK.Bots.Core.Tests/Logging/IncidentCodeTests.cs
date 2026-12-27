using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Incidents;
using IBK.Bots.Core.Localization;

namespace IBK.Bots.Core.Tests.Logging;

/// <summary>
/// The code a foreman reads out over the phone and an admin types back (ARCHITECTURE §5). It has to survive that
/// round trip: lower case, a missing prefix, and the letters people confuse with digits.
/// </summary>
public sealed class IncidentCodeTests
{
    [Theory]
    [InlineData(0L)]
    [InlineData(1L)]
    [InlineData(31L)]
    [InlineData(32L)]
    [InlineData(1000L)]
    [InlineData(123_456_789L)]
    [InlineData(long.MaxValue)]
    public void EveryIdSurvivesTheRoundTrip(long id)
    {
        string code = IncidentCode.For(ModuleCodes.Expenses, id);

        Assert.StartsWith("EX-", code, StringComparison.Ordinal);
        Assert.Equal(id, IncidentCode.Decode(code));
    }

    [Theory]
    [InlineData("EX-3F7K")]
    [InlineData("ex-3f7k")]
    [InlineData("3F7K")]
    [InlineData(" EX-3f7k ")]
    public void TheCodeIsReadTheWayPeopleRetypeIt(string typed) =>
        Assert.Equal(IncidentCode.Decode("EX-3F7K"), IncidentCode.Decode(typed));

    /// <summary>Crockford's forgiving letters: O is zero, I and L are one, U is V.</summary>
    [Fact]
    public void TheLettersPeopleConfuseAreForgiven()
    {
        Assert.Equal(IncidentCode.Decode("0"), IncidentCode.Decode("O"));
        Assert.Equal(IncidentCode.Decode("1"), IncidentCode.Decode("I"));
        Assert.Equal(IncidentCode.Decode("1"), IncidentCode.Decode("l"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("EX-")]
    [InlineData("не код")]
    [InlineData("EX-ZZZZZZZZZZZZZZZZZZ")]
    public void WhatIsNotACodeIsRefused(string? text) => Assert.Null(IncidentCode.Decode(text));

    [Theory]
    [InlineData(ModuleCodes.Expenses, "EX")]
    [InlineData(ModuleCodes.Staffing, "ST")]
    [InlineData(ModuleCodes.Materials, "MT")]
    [InlineData(ModuleCodes.Office, "OF")]
    [InlineData(ModuleCodes.Admin, "AD")]
    [InlineData(ModuleCodes.Core, "CO")]
    [InlineData(null, "CO")]
    public void EveryModuleHasItsTwoLetters(string? moduleCode, string expected) =>
        Assert.Equal(expected, IncidentCode.Prefix(moduleCode));

    /// <summary>
    /// The catalogue is the contract between the code and the people who read the messages: every registered code
    /// must have its Ukrainian texts, and every failure must say what happens next (plan/06 §4).
    /// </summary>
    [Fact]
    public void EveryRegisteredCodeHasItsUkrainianTexts()
    {
        EventCatalog catalogue = EventCatalog.CreateDefault();
        Texts texts = Texts.CreateDefault();
        List<string> missing = [];

        foreach (EventDefinition definition in catalogue.All())
        {
            if (!texts.Has(definition.UserTextKey, Languages.Default))
            {
                missing.Add($"{definition.Code}: {definition.UserTextKey}");
            }

            if (!texts.Has(definition.MonitoringTextKey, Languages.Default))
            {
                missing.Add($"{definition.Code}: {definition.MonitoringTextKey}");
            }

            if (definition.IsUserFacing && !texts.Has(definition.UserNextKey, Languages.Default))
            {
                missing.Add($"{definition.Code}: {definition.UserNextKey}");
            }
        }

        Assert.Empty(missing);
    }

    /// <summary>A code belongs to one thing only; registering it twice with a different meaning is refused.</summary>
    [Fact]
    public void ACodeCannotMeanTwoThings()
    {
        EventCatalog catalogue = new();
        EventDefinition definition = new("test.thing", ErrorLevel.Error, ModuleCodes.Core, "event.test.thing", "monitoring.test.thing");

        catalogue.Register(definition);
        catalogue.Register(definition with { });

        Assert.Throws<InvalidOperationException>(() => catalogue.Register(definition with { Level = ErrorLevel.Info }));
    }

    /// <summary>Every module has a display name in all three languages; the monitoring line starts with it.</summary>
    [Theory]
    [InlineData(Languages.Ukrainian)]
    [InlineData(Languages.English)]
    [InlineData(Languages.Russian)]
    public void EveryModuleNameIsTranslated(string language)
    {
        Texts texts = Texts.CreateDefault();

        Assert.All(ModuleCodes.All, code => Assert.True(
            texts.Has(ModuleCodes.NameKey(code), language),
            $"{ModuleCodes.NameKey(code)} is missing in {language}"));
    }

    /// <summary>A key nobody translated still reads as Ukrainian, never as the key itself.</summary>
    [Fact]
    public void AnUntranslatedKeyFallsBackToUkrainian()
    {
        Texts texts = Texts.CreateDefault();

        Assert.Equal(texts.Resolve("monitoring.core.log_gap", Languages.Ukrainian), texts.Resolve("monitoring.core.log_gap", "de"));
        Assert.Equal("nothing.here", texts.Resolve("nothing.here", Languages.Ukrainian));
    }

    [Fact]
    public void ArgumentsAreFormattedInvariantly()
    {
        Texts texts = Texts.CreateDefault();

        Assert.Equal("Код: EX-3F7K", texts.Resolve("incident.code", Languages.Ukrainian, "EX-3F7K"));
        Assert.Equal("Code: EX-3F7K", texts.Resolve("incident.code", Languages.English, "EX-3F7K"));
    }
}
