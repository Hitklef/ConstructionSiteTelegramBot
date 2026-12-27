using System.Globalization;
using System.Text.Json;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Data.Logging;
using Serilog.Events;

namespace IBK.Bots.Core.Logging;

/// <summary>
/// Turns a Serilog event into the row that goes into <c>core.app_log</c> (ARCHITECTURE §5): the properties named in
/// <see cref="LogProperties"/> become columns, everything else becomes the <c>properties</c> JSON, and the message is
/// rendered once here rather than on every read.
/// </summary>
internal static class LogEventMapper
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static AppLogRow ToRow(LogEvent logEvent, long id)
    {
        ArgumentNullException.ThrowIfNull(logEvent);

        return new AppLogRow(
            id,
            logEvent.Timestamp,
            (int)logEvent.Level,
            Text(logEvent, LogProperties.Module),
            Number(logEvent, LogProperties.Bot),
            Text(logEvent, LogProperties.EventCode),
            SecretMasker.Scrub(logEvent.RenderMessage(CultureInfo.InvariantCulture)),
            logEvent.Exception is { } exception ? SecretMasker.Scrub(exception.ToString()) : null,
            Uuid(logEvent, LogProperties.CorrelationId),
            Number(logEvent, LogProperties.TelegramUserId),
            Number(logEvent, LogProperties.UserId),
            Number(logEvent, LogProperties.ObjectId),
            Text(logEvent, LogProperties.SubjectType),
            Number(logEvent, LogProperties.SubjectId),
            (int?)Number(logEvent, LogProperties.DurationMs),
            Rest(logEvent)).Bounded();
    }

    /// <summary>The id the incident service already handed to a person, when there is one.</summary>
    public static long? PreAssignedId(LogEvent logEvent) => Number(logEvent, LogProperties.AppLogId);

    private static string? Text(LogEvent logEvent, string name) =>
        logEvent.Properties.TryGetValue(name, out LogEventPropertyValue? value) ? Scalar(value)?.ToString() : null;

    private static long? Number(LogEvent logEvent, string name)
    {
        object? value = logEvent.Properties.TryGetValue(name, out LogEventPropertyValue? property) ? Scalar(property) : null;
        return value switch
        {
            null => null,
            long number => number,
            int number => number,
            short number => number,
            string text when long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed) => parsed,
            IConvertible convertible => Try(convertible),
            _ => null,
        };

        static long? Try(IConvertible convertible)
        {
            try
            {
                return convertible.ToInt64(CultureInfo.InvariantCulture);
            }
            catch (Exception exception) when (exception is FormatException or InvalidCastException or OverflowException)
            {
                return null;
            }
        }
    }

    private static Guid? Uuid(LogEvent logEvent, string name)
    {
        object? value = logEvent.Properties.TryGetValue(name, out LogEventPropertyValue? property) ? Scalar(property) : null;
        return value switch
        {
            Guid guid => guid,
            string text when Guid.TryParse(text, out Guid parsed) => parsed,
            _ => null,
        };
    }

    private static object? Scalar(LogEventPropertyValue value) => value is ScalarValue scalar ? scalar.Value : value.ToString().Trim('"');

    /// <summary>Everything that did not become a column, as one JSON object; <see langword="null"/> when there is nothing left.</summary>
    private static string? Rest(LogEvent logEvent)
    {
        Dictionary<string, object?> rest = [];
        foreach (KeyValuePair<string, LogEventPropertyValue> property in logEvent.Properties)
        {
            if (LogProperties.Promoted.Contains(property.Key, StringComparer.Ordinal))
            {
                continue;
            }

            rest[property.Key] = property.Value is ScalarValue scalar ? scalar.Value : property.Value.ToString();
        }

        // A property value that looks like a credential is scrubbed too (SECURITY §4, part 24) — the message was.
        return rest.Count == 0 ? null : SecretMasker.Scrub(JsonSerializer.Serialize(rest, Json));
    }
}
