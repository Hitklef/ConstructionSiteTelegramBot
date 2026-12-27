using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Incidents;
using IBK.Bots.Core.Logging;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Serilog.Events;
using Serilog.Formatting.Display;
using Serilog.Parsing;

namespace IBK.Bots.Security.Tests.Logging;

/// <summary>
/// SECURITY §4 "Secrets": whatever shape a credential takes, it does not survive the way into <c>core.app_log</c> or
/// into the monitoring group — plan/24 §7: a bot token pasted into a message by a user does not appear in either.
/// </summary>
public sealed partial class SecretMaskingTests
{
    private const string BotToken = "1234567890:AAH-abcdefghijklmnopqrstuvwxyz012345";

    [Theory]
    [InlineData("token " + BotToken + " leaked", "token 1234••• leaked")]
    [InlineData("real shape 123456789:AAHdqTcvCH1vGWJxfSeofSAs0K5PALDsaw_ end", "real shape 1234••• end")]
    [InlineData("Authorization: Bearer ya29.a0AfH6SMBxyz_1234567890abcdef", "Authorization: Bearer ya29•••")]
    [InlineData("key sk-proj-1234567890abcdefghijklmnop end", "key sk-p••• end")]
    [InlineData("refresh 1//0gabcdefghijklmnopqrstuvwxyz1234 ok", "refresh 1//0••• ok")]
    [InlineData("nothing secret here: 12345:short", "nothing secret here: 12345:short")]
    public void SecretShapesAreMaskedAndOrdinaryTextIsNot(string input, string expected) => Assert.Equal(expected, SecretMasker.Scrub(input));

    /// <summary>The longest message a row keeps (times three) goes through untouched — and quickly: the sink maps every line through this.</summary>
    [Fact]
    public void ALongOrdinaryMessageIsLeftAlone()
    {
        string message = new string('x', 12_000) + " 2026-09-18 12:30 " + new string('я', 3_000);

        Assert.Equal(message, SecretMasker.Scrub(message));
        Assert.False(SecretMasker.Contains(message));
    }

    [Fact]
    public void APrivateKeyBlockIsMaskedWhole()
    {
        const string key = "-----BEGIN PRIVATE KEY-----\nMIIEvQIBADANBgkqhkiG9w0BAQEFAASCBKcwggSjAgEAAoIBAQC7\n-----END PRIVATE KEY-----";

        string scrubbed = SecretMasker.Scrub("config: " + key + " tail");

        Assert.DoesNotContain("MIIEvQ", scrubbed, StringComparison.Ordinal);
        Assert.Contains("-----BEGIN PRIVATE KEY-----" + SecretMasker.Mask + "-----END PRIVATE KEY-----", scrubbed, StringComparison.Ordinal);
        Assert.EndsWith(" tail", scrubbed, StringComparison.Ordinal);
        Assert.True(SecretMasker.Contains(key));
        Assert.False(SecretMasker.Contains("a perfectly ordinary sentence with numbers 2026-09-18 and 12:30"));
    }

    /// <summary>plan/24 §7: the token goes into a log line as message, exception and property — the row has none of it.</summary>
    [DatabaseFact]
    public async Task ATokenLoggedByAnybodyDoesNotReachTheDatabaseAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(ATokenLoggedByAnybodyDoesNotReachTheDatabaseAsync), logToDatabase: true);
        ILogger logger = harness.Services.GetRequiredService<ILoggerFactory>().CreateLogger("SecretMaskingTests");

        LogPasted(logger, new InvalidOperationException("Telegram refused token " + BotToken), "our token is " + BotToken, BotToken);
        Assert.True(await harness.Sink!.WaitForIdleAsync(TimeSpan.FromSeconds(30)));

        await using NpgsqlConnection owner = await harness.OpenOwnerAsync();
        await using NpgsqlCommand command = new("SELECT message, exception, properties::text FROM core.app_log WHERE message LIKE 'A foreman pasted%' ORDER BY id DESC LIMIT 1", owner);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync(), "the log line never reached the database");
        string message = reader.GetString(0);
        string exception = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
        string properties = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);

        Assert.DoesNotContain(BotToken, message, StringComparison.Ordinal);
        Assert.DoesNotContain(BotToken, exception, StringComparison.Ordinal);
        Assert.DoesNotContain(BotToken, properties, StringComparison.Ordinal);
        Assert.Contains("1234" + SecretMasker.Mask, message, StringComparison.Ordinal);
    }

    /// <summary>The monitoring group reads the formatter's text; the detail an incident quotes is scrubbed there too.</summary>
    [DatabaseFact]
    public async Task ATokenInAnIncidentDoesNotReachTheMonitoringGroupAsync()
    {
        await using MasterDataHarness harness = await MasterDataHarness.CreateAsync(nameof(ATokenInAnIncidentDoesNotReachTheMonitoringGroupAsync));
        MonitoringFormatter formatter = harness.Services.GetRequiredService<MonitoringFormatter>();

        await harness.Services.GetRequiredService<IIncidentService>().RecordAsync(
            new AppError(CoreEvents.BotUnavailable, ErrorLevel.Error, "getMe failed for " + BotToken),
            new IncidentContext(),
            CancellationToken.None);

        MonitoringMessage posted = Assert.Single(harness.Monitoring.Messages, message => message.Definition.Code == CoreEvents.BotUnavailable);
        string text = formatter.Format(posted);
        Assert.DoesNotContain(BotToken, text, StringComparison.Ordinal);
        Assert.Contains("1234" + SecretMasker.Mask, text, StringComparison.Ordinal);
    }

    /// <summary>The text sinks (the console) get the same treatment through <see cref="ScrubbingFormatter"/> — a key in an exception included.</summary>
    [Fact]
    public void AFormatterWrappedInTheScrubberWritesNoSecret()
    {
        const string key = "-----BEGIN PRIVATE KEY-----\nMIIEvQIBADANBgkqhkiG9w0BAQEFAASCBKcwggSjAgEAAoIBAQC7\n-----END PRIVATE KEY-----";
        ScrubbingFormatter formatter = new(new MessageTemplateTextFormatter("{Message:lj}{NewLine}{Exception}", System.Globalization.CultureInfo.InvariantCulture));
        LogEvent logEvent = new(
            DateTimeOffset.UtcNow,
            LogEventLevel.Error,
            new InvalidOperationException("Drive credentials rejected: " + key),
            new MessageTemplateParser().Parse("Token {Token} refused"),
            [new LogEventProperty("Token", new ScalarValue(BotToken))]);
        using StringWriter output = new(System.Globalization.CultureInfo.InvariantCulture);

        formatter.Format(logEvent, output);

        string text = output.ToString();
        Assert.DoesNotContain(BotToken, text, StringComparison.Ordinal);
        Assert.DoesNotContain("MIIEvQ", text, StringComparison.Ordinal);
        Assert.Contains("Token 1234" + SecretMasker.Mask + " refused", text, StringComparison.Ordinal);
        Assert.Contains("-----BEGIN PRIVATE KEY-----" + SecretMasker.Mask + "-----END PRIVATE KEY-----", text, StringComparison.Ordinal);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "A foreman pasted {Text} into the chat ({Token})")]
    private static partial void LogPasted(ILogger logger, Exception exception, string text, string token);
}
