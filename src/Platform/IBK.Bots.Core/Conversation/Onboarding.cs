using System.Text.Json;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Ui;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Conversation;

/// <summary>
/// How a person the bot has never seen becomes a person it can serve (plan/08 §4, UI_KIT §5). One question, asked with
/// Telegram's own contact button, because a phone number is the identity the office already knows and typing one is
/// exactly the kind of work this platform exists to remove.
/// Three answers are possible and all three are final: the number is in the directory and the account is bound; the
/// number belongs to somebody else's contact card and is refused; the number is unknown and the person is told to
/// speak to an admin — and nothing else, because who is in the directory is not something a stranger learns here.
/// </summary>
public sealed partial class Onboarding(
    IUserDirectory users,
    IUserAdministration people,
    IInvites invites,
    IInviteResolver resolver,
    ISettings settings,
    Screens screens,
    ITexts texts,
    ILogger<Onboarding> logger)
{
    /// <summary>The setting that narrows who a stranger is told to contact (plan/05 §4, plan/08 §4).</summary>
    public const string ContactsSetting = "admin.contact_user_ids";

    /// <summary>How many people a stranger is pointed at, at most; a list of everybody is not an answer.</summary>
    public const int ContactsShown = 3;

    /// <summary>What onboarding decided.</summary>
    /// <param name="Screen">What to send.</param>
    /// <param name="User">The person, once they are bound; <see langword="null"/> while they are not.</param>
    /// <param name="Invite">
    /// The invitation this binding spent, when an administrator had issued one (plan/18 §4). The engine tells the
    /// administrator who issued it; nothing else depends on it, because an invitation is never what let somebody in.
    /// </param>
    public sealed record Outcome(Screen Screen, UserInfo? User = null, Invite? Invite = null);

    /// <summary>The whole of onboarding: ask, or read the answer.</summary>
    public async Task<Outcome> HandleAsync(IncomingUpdate update, string language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);

        if (update.Contact is not { } contact)
        {
            // A person who arrived through an administrator's link is asked in *their* language rather than in
            // whatever their Telegram client is set to. It is the only thing the code in the link is used for: it
            // names a row, it is not spent here, and the phone still has to match.
            return new Outcome(screens.AskForContact(await InvitedLanguageAsync(update, language, cancellationToken)));
        }

        // Telegram fills UserId only when a person shares their own card. Anything else is somebody else's number,
        // and binding it would hand one foreman another foreman's records.
        if (contact.TelegramUserId != update.TelegramUserId)
        {
            LogForeignContact(logger, update.TelegramUserId);
            return new Outcome(screens.AskForContact(language) with { Hint = texts.Resolve("onboarding.foreign_contact", language) });
        }

        if (!PhoneNumber.TryNormalise(contact.Phone, out string phone) || users.FindByPhone(phone) is not { } person)
        {
            return new Outcome(screens.ContactAdmin(language, Admins()));
        }

        if (!person.IsActive)
        {
            return new Outcome(screens.ContactAdmin(language, Admins()));
        }

        Result<UserInfo> bound = await people.BindTelegramAsync(phone, update.TelegramUserId, update.Username, cancellationToken);
        if (!bound.IsSuccess)
        {
            LogBindFailed(logger, bound.Error?.Code ?? "unknown");
            return new Outcome(screens.ContactAdmin(language, Admins()));
        }

        LogBound(logger, bound.Value!.Id, update.TelegramUserId);

        // Spent by the binding and by nothing else: opening a link is not joining, and an invitation that is never
        // taken up simply expires.
        Invite? accepted = await invites.AcceptAsync(bound.Value.Id, cancellationToken);
        return new Outcome(screens.AskForContact(language), bound.Value, accepted);
    }

    /// <summary>
    /// The language a person is served in. For somebody the platform knows it is their own setting, which an admin or
    /// they themselves chose in Help; for a stranger it is what their Telegram client says, because that is the only
    /// thing we know about them — and it is what the account is bound with, so the first greeting is already right.
    /// </summary>
    public static string LanguageOf(UserInfo? person, IncomingUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);

        if (person is not null && Languages.IsSupported(person.Language))
        {
            return person.Language;
        }

        string? tag = update.Language;
        if (tag is null)
        {
            return Languages.Default;
        }

        int dash = tag.IndexOf('-', StringComparison.Ordinal);
        string code = dash < 0 ? tag : tag[..dash];
        return Languages.IsSupported(code) ? code : Languages.Default;
    }

    /// <summary>
    /// The language of the person an invitation names, when this <c>/start</c> carried one. Everything about it is
    /// best-effort: an unknown, spent or expired code, or a code for somebody already bound, simply leaves the
    /// client's own language in place.
    /// </summary>
    private async Task<string> InvitedLanguageAsync(IncomingUpdate update, string language, CancellationToken cancellationToken)
    {
        if (update.Command is not { Name: "start" } command || Invite.CodeOf(command.Argument) is not { } code)
        {
            return language;
        }

        string? phone = await resolver.ResolveAsync(code, cancellationToken);
        return phone is not null && users.FindByPhone(phone) is { } invited && Languages.IsSupported(invited.Language)
            ? invited.Language
            : language;
    }

    /// <summary>
    /// The people a stranger may be told to contact: the administrators bound to Telegram, or — when
    /// <c>admin.contact_user_ids</c> names anybody — only those of them. The list is read leniently, because an
    /// administrator edits it by hand: an id that is not an administrator, or not a number, is simply not offered,
    /// and a list that offers nobody falls back to every administrator rather than to an empty screen.
    /// </summary>
    private IReadOnlyList<UserInfo> Admins()
    {
        IReadOnlyList<UserInfo> admins = [.. users.WithRole(RoleCodes.Admin).Where(static admin => admin.TelegramUserId is not null)];
        IReadOnlyList<long> chosen = ContactIds(settings.ResolveRaw(ContactsSetting));
        IReadOnlyList<UserInfo> narrowed = [.. chosen.Select(id => admins.FirstOrDefault(admin => admin.Id == id)).OfType<UserInfo>()];
        return [.. (narrowed.Count > 0 ? narrowed : admins).Take(ContactsShown)];
    }

    /// <summary>The ids in the setting's JSON array, in the order written; anything that is not one is skipped.</summary>
    public static IReadOnlyList<long> ContactIds(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            return [.. document.RootElement.EnumerateArray()
                .Where(static element => element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out _))
                .Select(static element => element.GetInt64())
                .Distinct()];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{TelegramUserId} shared somebody else's contact during onboarding")]
    private static partial void LogForeignContact(ILogger logger, long telegramUserId);

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} bound their Telegram account {TelegramUserId}")]
    private static partial void LogBound(ILogger logger, long userId, long telegramUserId);

    // The number itself never reaches the log: it is the identity of a real person (SECURITY §2).
    [LoggerMessage(Level = LogLevel.Warning, Message = "Binding a known phone to a Telegram account failed ({Reason})")]
    private static partial void LogBindFailed(ILogger logger, string reason);
}
