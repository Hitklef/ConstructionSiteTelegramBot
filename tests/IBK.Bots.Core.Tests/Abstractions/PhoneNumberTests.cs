using IBK.Bots.Core.Abstractions.MasterData;

namespace IBK.Bots.Core.Tests.Abstractions;

/// <summary>
/// plan/05 §4: the phone number is the identity of a person, so every spelling of the same number must end as the same
/// string. People type it four ways and Telegram sends a fifth.
/// </summary>
public sealed class PhoneNumberTests
{
    [Theory]
    [InlineData("0501234567", "+380501234567")]
    [InlineData("380501234567", "+380501234567")]
    [InlineData("+380501234567", "+380501234567")]
    [InlineData("+38 (050) 123-45-67", "+380501234567")]
    [InlineData("  050 123 45 67  ", "+380501234567")]
    [InlineData("00380501234567", "+380501234567")]
    [InlineData("501234567", "+380501234567")]
    [InlineData("+48123456789", "+48123456789")]
    public void EverySpellingOfOneNumberNormalisesToTheSameStringAsync(string input, string expected)
    {
        Assert.True(PhoneNumber.TryNormalise(input, out string normalised));
        Assert.Equal(expected, normalised);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("12345")]
    [InlineData("050123456")]
    [InlineData("телефон")]
    [InlineData("+0501234567")]
    [InlineData("+3805012345678901234")]
    public void WhatIsNotAPhoneNumberIsRefused(string? input)
    {
        Assert.False(PhoneNumber.TryNormalise(input, out string normalised));
        Assert.Equal(string.Empty, normalised);
    }
}
