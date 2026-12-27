using System.Globalization;
using System.Text;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Logging;

namespace IBK.Bots.Core.Incidents;

/// <summary>
/// The three lines the monitoring group gets (ARCHITECTURE §5):
/// <code>
/// 🔴 Витрати · 14:32 · Петро Прораб · Соняшник
/// Помилка обробки витрати: таблиця не відповідає
/// Код EX-3F7K · ×12
/// </code>
/// The first line is scannable, the second is what happened in words, the third is what to quote. Nothing in a
/// monitoring message is a secret: it names people and objects, never tokens, keys or phone numbers (SECURITY §2).
/// </summary>
public sealed class MonitoringFormatter(ITexts texts, IUserDirectory users, IObjectDirectory objects, TimeZoneInfo timeZone)
{
    /// <summary>Kyiv time is what the people reading the group live in.</summary>
    public const string DefaultTimeZone = "Europe/Kyiv";

    public static TimeZoneInfo ResolveTimeZone(string? id)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id ?? DefaultTimeZone);
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.Utc;
        }
    }

    public string Format(MonitoringMessage message, int repeated = 1)
    {
        ArgumentNullException.ThrowIfNull(message);

        StringBuilder text = new();
        text.Append(message.Definition.Light)
            .Append(' ')
            .Append(texts.Resolve(ModuleCodes.NameKey(message.Definition.ModuleCode), Languages.Default))
            .Append(" · ")
            .Append(TimeZoneInfo.ConvertTime(message.At, timeZone).ToString("HH:mm", CultureInfo.InvariantCulture))
            .Append(" · ")
            .Append(Who(message.Context))
            .Append(" · ")
            .Append(Where(message.Context));

        // Whatever the detail quotes — a request, an exception, a foreman's text — reaches the group without its secrets (SECURITY §4, part 24).
        text.Append('\n').Append(SecretMasker.Scrub(message.Text.Trim()));

        text.Append('\n').Append("Код ").Append(message.Code);
        if (repeated > 1)
        {
            text.Append(" · ").Append(texts.Resolve("monitoring.repeated", Languages.Default, repeated));
        }

        if (message.Context.CorrelationId is { } correlation)
        {
            text.Append(" · ").Append(correlation.ToString("N", CultureInfo.InvariantCulture)[..8]);
        }

        return text.ToString();
    }

    /// <summary>The person, by name when the platform knows them, by Telegram id when it does not yet.</summary>
    private string Who(IncidentContext context)
    {
        if (context.UserId is { } userId && users.FindById(userId) is { } user)
        {
            return user.FullName;
        }

        if (context.TelegramUserId is { } telegramId)
        {
            return "tg:" + telegramId.ToString(CultureInfo.InvariantCulture);
        }

        return texts.Resolve("monitoring.nobody", Languages.Default);
    }

    private string Where(IncidentContext context) =>
        context.ObjectId is { } objectId && objects.FindById(objectId) is { } site
            ? site.Name
            : texts.Resolve("monitoring.no_object", Languages.Default);
}
