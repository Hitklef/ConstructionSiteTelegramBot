using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.MasterData;

namespace IBK.Bots.Core.Tests.MasterData;

/// <summary>
/// plan/05 §7 (A02): the resolution order is person → object → global, so a rule made for one foreman beats the rule of
/// his site, and a site's rule beats the platform's. The scoped flag decides whether overrides count at all.
/// </summary>
public sealed class SettingsResolutionTests
{
    private const string Key = "confirm.staffing";
    private const long ObjectX = 10;
    private const long ObjectW = 11;
    private const long UserY = 20;
    private const long UserZ = 21;

    /// <summary>The example from the plan: global true, object X false, person Y true.</summary>
    private static SettingsSnapshot Example(bool isScoped = true) => new(
    [
        new SettingDescriptor(Key, SettingValueTypes.Bool, "true", null, $"setting.{Key}.description", isScoped,
        [
            new SettingOverrideInfo(SettingScopes.ObjectScope, ObjectX, "false"),
            new SettingOverrideInfo(SettingScopes.UserScope, UserY, "true"),
        ]),
    ]);

    [Fact]
    public void ThePersonOverrideWinsOverTheObjectOne() =>
        Assert.True(Example().Resolve<bool>(Key, UserY, ObjectX));

    [Fact]
    public void TheObjectOverrideAppliesToEverybodyElseOnThatObject() =>
        Assert.False(Example().Resolve<bool>(Key, UserZ, ObjectX));

    [Fact]
    public void WithoutAnyOverrideTheGlobalValueApplies() =>
        Assert.True(Example().Resolve<bool>(Key, UserZ, ObjectW));

    [Fact]
    public void ThePersonOverrideAppliesOnEveryObject() =>
        Assert.True(Example().Resolve<bool>(Key, UserY, ObjectW));

    /// <summary>A key that is not scoped ignores overrides even when rows exist — the flag is the contract.</summary>
    [Fact]
    public void AnUnscopedKeyIgnoresItsOverrides() =>
        Assert.True(Example(isScoped: false).Resolve<bool>(Key, UserY, ObjectX));

    [Fact]
    public void AnUnknownKeyResolvesToTheDefaultOfItsTypeInsteadOfThrowing()
    {
        Assert.Null(Example().Resolve("nobody.asked.for.this", UserY, ObjectX));
        Assert.Equal(0, Example().Resolve<int>("nobody.asked.for.this", UserY, ObjectX));
        Assert.False(Example().Resolve<bool>("nobody.asked.for.this", UserY, ObjectX));
    }

    /// <summary>Values are invariant text (DB_SCHEMA §1.3): a comma decimal or a local time format must not be accepted.</summary>
    [Theory]
    [InlineData("0.80", 0.80)]
    [InlineData("1", 1.0)]
    [InlineData("0,80", 0.0)]
    [InlineData("not a number", 0.0)]
    public void DecimalsAreParsedInvariantly(string raw, double expected) =>
        Assert.Equal((decimal)expected, SettingsSnapshot.Convert<decimal>(raw));

    [Theory]
    [InlineData("18:00", 18, 0)]
    [InlineData("06:30", 6, 30)]
    public void TimesAreParsedAsHoursAndMinutes(string raw, int hour, int minute) =>
        Assert.Equal(new TimeOnly(hour, minute), SettingsSnapshot.Convert<TimeOnly>(raw));

    /// <summary>A value that cannot be parsed never takes a screen down; the administration service is what refuses it.</summary>
    [Fact]
    public void AnUnparsableValueYieldsTheDefaultOfTheType()
    {
        Assert.Equal(0, SettingsSnapshot.Convert<int>("ten"));
        Assert.False(SettingsSnapshot.Convert<bool>("maybe"));
        Assert.Null(SettingsSnapshot.Convert<string?>(null));
    }
}
