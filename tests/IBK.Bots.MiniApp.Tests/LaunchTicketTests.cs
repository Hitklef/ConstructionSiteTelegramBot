using IBK.Bots.Core.Abstractions.MiniApp;

namespace IBK.Bots.MiniApp.Tests;

/// <summary>
/// The bot's launch ticket (plan/20 §4 revision 2026-10-06): what lets a page opened from a bottom-keyboard button
/// in, since Telegram gives such a page no init data. Like the init-data tests, these are about the shapes a forgery
/// takes — another account, another bot, another token, a later expiry, a stale one, a mangled one — and a ticket is
/// believed only when every part of it is the bot's own.
/// </summary>
public sealed class LaunchTicketTests
{
    private const string Token = "7123456789:AAHdqTcvCH1vGWJxfSeofSAs0K5PALDsaw";

    private static readonly DateTimeOffset Now = new(2026, 10, 6, 17, 20, 0, TimeSpan.Zero);

    private static readonly TimeSpan Day = TimeSpan.FromHours(24);

    [Fact]
    public void ATicketTheBotIssuedIsBelievedForItsPersonAndItsBot()
    {
        string ticket = LaunchTicket.Issue("main", Token, 770001, LaunchTicket.ExpiresAt(Now, Day));

        LaunchTicketResult result = LaunchTicket.Validate(ticket, TokenOf, Now, Day);

        Assert.True(result.IsValid, result.Reason);
        Assert.Equal(("main", 770001L), (result.Bot, result.TelegramUserId));
    }

    /// <summary>Rounded up to the next hour, so one person's keyboard is the same keyboard for an hour.</summary>
    [Fact]
    public void ATicketLastsItsLifetimeFromTheNextFullHour()
    {
        DateTimeOffset expires = LaunchTicket.ExpiresAt(Now, Day);

        Assert.Equal(new DateTimeOffset(2026, 10, 7, 18, 0, 0, TimeSpan.Zero), expires);
        Assert.Equal(
            LaunchTicket.Issue("main", Token, 770001, expires),
            LaunchTicket.Issue("main", Token, 770001, LaunchTicket.ExpiresAt(Now.AddMinutes(39), Day)));
    }

    [Fact]
    public void AnotherAccountInTheSameTicketBreaksTheSignature()
    {
        string ticket = LaunchTicket.Issue("main", Token, 770001, LaunchTicket.ExpiresAt(Now, Day));
        string forged = ticket.Replace(".770001.", ".770002.", StringComparison.Ordinal);

        Assert.Equal("signature does not match", LaunchTicket.Validate(forged, TokenOf, Now, Day).Reason);
    }

    [Fact]
    public void ALaterExpiryInTheSameTicketBreaksTheSignature()
    {
        DateTimeOffset expires = LaunchTicket.ExpiresAt(Now, Day);
        string ticket = LaunchTicket.Issue("main", Token, 770001, expires);
        string later = ticket.Replace(
            "." + expires.ToUnixTimeSeconds() + ".",
            "." + expires.AddHours(1).ToUnixTimeSeconds() + ".",
            StringComparison.Ordinal);

        Assert.Equal("signature does not match", LaunchTicket.Validate(later, TokenOf, Now, Day).Reason);
    }

    /// <summary>A ticket signed under somebody else's token — another bot, a revoked token — is not this bot's.</summary>
    [Fact]
    public void ATicketSignedUnderAnotherTokenIsRefused()
    {
        string ticket = LaunchTicket.Issue("main", "1:another-token", 770001, LaunchTicket.ExpiresAt(Now, Day));

        Assert.Equal("signature does not match", LaunchTicket.Validate(ticket, TokenOf, Now, Day).Reason);
    }

    [Fact]
    public void ATicketOfABotThisProcessDoesNotKnowIsRefused()
    {
        string ticket = LaunchTicket.Issue("other", Token, 770001, LaunchTicket.ExpiresAt(Now, Day));

        Assert.Equal("unknown bot", LaunchTicket.Validate(ticket, TokenOf, Now, Day).Reason);
    }

    [Fact]
    public void AnExpiredTicketIsRefused()
    {
        string ticket = LaunchTicket.Issue("main", Token, 770001, LaunchTicket.ExpiresAt(Now, Day));

        Assert.Equal("expired", LaunchTicket.Validate(ticket, TokenOf, Now.AddHours(26), Day).Reason);
    }

    /// <summary>Signed with the right token but longer-lived than any ticket issued now could be — a lifetime since shortened.</summary>
    [Fact]
    public void ATicketThatLivesLongerThanTheLifetimeIsRefused()
    {
        string ticket = LaunchTicket.Issue("main", Token, 770001, LaunchTicket.ExpiresAt(Now, TimeSpan.FromDays(7)));

        Assert.Equal("expires too late", LaunchTicket.Validate(ticket, TokenOf, Now, Day).Reason);
    }

    /// <summary>A bot's name may have a dot in it; the ticket is read from the right.</summary>
    [Fact]
    public void ABotNameWithADotIsReadBack()
    {
        string ticket = LaunchTicket.Issue("ibk.test", Token, 5, LaunchTicket.ExpiresAt(Now, Day));

        LaunchTicketResult result = LaunchTicket.Validate(ticket, name => name == "ibk.test" ? Token : null, Now, Day);

        Assert.True(result.IsValid, result.Reason);
        Assert.Equal(("ibk.test", 5L), (result.Bot, result.TelegramUserId));
    }

    /// <summary>No parser may throw on any input (SECURITY §4): whatever comes in is a refusal with a reason.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("main")]
    [InlineData("main.1.2")]
    [InlineData(".770001.1791400000.abc")]
    [InlineData("main.-5.1791400000.abc")]
    [InlineData("main.770001.later.abc")]
    [InlineData("main.770001.99999999999999999999.abc")]
    [InlineData("main.770001.1791400000.")]
    [InlineData("main.770001.1791400000.!!!!")]
    [InlineData("main.770001.1791400000.AAAA")]
    [InlineData("main.770001.9223372036854775807.AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public void AnythingElseIsRefusedWithoutThrowing(string? ticket)
    {
        LaunchTicketResult result = LaunchTicket.Validate(ticket, TokenOf, Now, Day);

        Assert.False(result.IsValid);
        Assert.NotNull(result.Reason);
    }

    [Fact]
    public void ATooLongTicketIsRefusedBeforeItIsRead()
    {
        Assert.Equal("no ticket", LaunchTicket.Validate(new string('a', 600), TokenOf, Now, Day).Reason);
    }

    /// <summary>The ticket goes after whatever query the route has, and before Telegram's own fragment if there is one.</summary>
    [Theory]
    [InlineData("https://bot.test/app/admin/people", "https://bot.test/app/admin/people?ticket=T.1.2.s")]
    [InlineData("https://bot.test/app/admin/person?user=7", "https://bot.test/app/admin/person?user=7&ticket=T.1.2.s")]
    [InlineData("https://bot.test/app/x?a=1#top", "https://bot.test/app/x?a=1&ticket=T.1.2.s#top")]
    public void TheTicketIsAppendedToTheAddress(string url, string expected)
    {
        Assert.Equal(expected, LaunchTicket.AppendTo(url, "T.1.2.s"));
    }

    private static string? TokenOf(string bot) => bot == "main" ? Token : null;
}
