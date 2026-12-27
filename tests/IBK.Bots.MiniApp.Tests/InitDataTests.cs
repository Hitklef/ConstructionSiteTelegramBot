using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Web;

namespace IBK.Bots.MiniApp.Tests;

/// <summary>
/// The signature check (plan/20 §4). This one function is the whole of the Mini App's authentication: everything
/// behind it trusts that a request which got this far belongs to the Telegram account it names. So the tests are
/// about the ways a forgery is shaped — a changed field, a borrowed hash, a repeated key, a stale date — and the
/// vectors are built here the way Telegram builds them rather than pasted from a capture, because a pasted vector
/// proves the code agrees with one recording and a built one proves it agrees with the algorithm.
/// </summary>
public sealed class InitDataTests
{
    private const string Token = "7123456789:AAHdqTcvCH1vGWJxfSeofSAs0K5PALDsaw";

    private static readonly DateTimeOffset Now = new(2026, 9, 21, 12, 0, 0, TimeSpan.Zero);

    private static readonly TimeSpan Day = TimeSpan.FromHours(24);

    [Fact]
    public void SignedInitDataIsAccepted()
    {
        InitDataResult result = InitData.Validate(Sign(Now), Token, Day, Now);

        Assert.True(result.IsValid);
        Assert.Null(result.Reason);
        Assert.Equal(4242, result.TelegramUserId);
        Assert.Equal("uk", result.Language);
    }

    /// <summary>The point of the whole exercise: a field changed after signing invalidates the signature.</summary>
    [Fact]
    public void ChangingAnyFieldBreaksTheSignature()
    {
        string signed = Sign(Now);
        string tampered = signed.Replace("4242", "4243", StringComparison.Ordinal);

        Assert.NotEqual(signed, tampered);
        Assert.False(InitData.Validate(tampered, Token, Day, Now).IsValid);
    }

    /// <summary>A signature from another bot is a signature from nobody.</summary>
    [Fact]
    public void ASignatureFromAnotherTokenIsRefused() =>
        Assert.False(InitData.Validate(Sign(Now, token: "111:OTHER"), Token, Day, Now).IsValid);

    [Fact]
    public void ExpiredInitDataIsRefused()
    {
        InitDataResult result = InitData.Validate(Sign(Now.AddHours(-25)), Token, Day, Now);

        Assert.False(result.IsValid);
        Assert.Equal("expired", result.Reason);
    }

    /// <summary>A date in the future would otherwise mint a token that never expires.</summary>
    [Fact]
    public void InitDataSignedInTheFutureIsRefused()
    {
        InitDataResult result = InitData.Validate(Sign(Now.AddHours(2)), Token, Day, Now);

        Assert.False(result.IsValid);
        Assert.Equal("auth_date is in the future", result.Reason);
    }

    /// <summary>
    /// A repeated key is how a forger makes the string that was signed and the values that are read disagree: the
    /// check string takes one of them and the parser the other. Neither is taken here — the whole thing is refused.
    /// </summary>
    [Fact]
    public void ARepeatedFieldIsRefused()
    {
        string signed = Sign(Now);

        InitDataResult result = InitData.Validate(signed + "&auth_date=9999999999", Token, Day, Now);

        Assert.False(result.IsValid);
        Assert.Equal("repeated field", result.Reason);
    }

    [Theory]
    [InlineData("", "no init data")]
    [InlineData("user=%7B%7D", "no hash")]
    [InlineData("hash", "malformed field")]
    [InlineData("hash=zz", "hash is not a signature")]
    public void MalformedInitDataIsRefusedWithoutThrowing(string initData, string reason) =>
        Assert.Equal(reason, InitData.Validate(initData, Token, Day, Now).Reason);

    [Fact]
    public void WithoutABotTokenNothingIsAccepted() =>
        Assert.Equal("no bot token configured", InitData.Validate(Sign(Now), string.Empty, Day, Now).Reason);

    /// <summary>A signature over the right fields but with the halves of the derivation swapped must not pass.</summary>
    [Fact]
    public void TheSecretIsDerivedTheWayTelegramDerivesIt()
    {
        Dictionary<string, string> fields = Fields(Now);
        string check = string.Join('\n', fields.OrderBy(static field => field.Key, StringComparer.Ordinal).Select(static field => $"{field.Key}={field.Value}"));

        // The wrong way round: HMAC(token, "WebAppData") instead of HMAC("WebAppData", token).
        byte[] wrong = HMACSHA256.HashData(Encoding.UTF8.GetBytes(Token), Encoding.UTF8.GetBytes("WebAppData"));
        string hash = Convert.ToHexStringLower(HMACSHA256.HashData(wrong, Encoding.UTF8.GetBytes(check)));

        Assert.False(InitData.Validate(Query(fields) + "&hash=" + hash, Token, Day, Now).IsValid);
    }

    /// <summary>
    /// Telegram's newer <c>signature</c> field (its Ed25519 key for third parties) is signed with the rest: it is in
    /// the check string of the bot-token check, and left out only of the third-party one. Until 2026-10-06 this test
    /// asserted the opposite, the code agreed with it, and every real init data — Telegram sends the field with each
    /// one — was refused on the server with "signature does not match".
    /// </summary>
    [Fact]
    public void TheThirdPartySignatureFieldIsPartOfWhatIsSigned()
    {
        Dictionary<string, string> fields = Fields(Now);
        fields["signature"] = "W_aL1kSIbEIe0ywlNkXsWwIPk5WnBzS2V5n2J3OxnZ-vRjo8YqQgH0VeSiwyXzUQ9iXb1jcj3mGx5cLcZQ4eCA";

        Assert.True(InitData.Validate(Sign(fields, Token), Token, Day, Now).IsValid);
        Assert.False(InitData.Validate(Sign(Now) + "&signature=abc123", Token, Day, Now).IsValid);
    }

    private static Dictionary<string, string> Fields(DateTimeOffset signedAt) =>
        new(StringComparer.Ordinal)
        {
            ["query_id"] = "AAHdqTcvAAAAAN2pNy9ZGnAR",
            ["user"] = """{"id":4242,"first_name":"Віталій","username":"vs","language_code":"uk"}""",
            ["auth_date"] = signedAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
        };

    /// <summary>Telegram's own algorithm, written out, so the tests prove the code against it and not against itself.</summary>
    private static string Sign(DateTimeOffset signedAt, string token = Token) => Sign(Fields(signedAt), token);

    private static string Sign(Dictionary<string, string> fields, string token)
    {
        string check = string.Join(
            '\n',
            fields.OrderBy(static field => field.Key, StringComparer.Ordinal).Select(static field => $"{field.Key}={field.Value}"));

        byte[] secret = HMACSHA256.HashData(Encoding.UTF8.GetBytes("WebAppData"), Encoding.UTF8.GetBytes(token));
        string hash = Convert.ToHexStringLower(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(check)));
        return Query(fields) + "&hash=" + hash;
    }

    private static string Query(Dictionary<string, string> fields) =>
        string.Join('&', fields.Select(static field => $"{HttpUtility.UrlEncode(field.Key)}={HttpUtility.UrlEncode(field.Value)}"));
}
