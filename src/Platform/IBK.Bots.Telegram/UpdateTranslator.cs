using IBK.Bots.Core.Abstractions.Telegram;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace IBK.Bots.Telegram;

/// <summary>
/// The border crossing (plan/07 §2): a <c>Telegram.Bot</c> payload becomes an <see cref="IncomingUpdate"/> here, and
/// nothing on the other side ever sees Telegram's types again. Anything the platform does not act on becomes
/// <see cref="IncomingKind.Unknown"/> rather than being dropped, so that the dispatcher can still record it, count it
/// and answer the person — an update nobody can explain is still an update somebody sent.
/// </summary>
internal static class UpdateTranslator
{
    /// <summary>The update types the platform asks Telegram for; everything else is never delivered (plan/07 §4).</summary>
    public static IReadOnlyList<UpdateType> AllowedUpdates { get; } =
        [UpdateType.Message, UpdateType.CallbackQuery, UpdateType.EditedMessage];

    /// <summary>Image types accepted when sent as a file rather than as a photo (plan/07 §4).</summary>
    private static readonly string[] ImageMimeTypes = ["image/jpeg", "image/png", "image/heic", "image/heif", "image/webp"];

    public static IncomingUpdate? Translate(string bot, Update update)
    {
        if (update.CallbackQuery is { } callback)
        {
            return FromCallback(bot, update, callback);
        }

        Message? message = update.Message ?? update.EditedMessage;
        return message is null ? null : FromMessage(bot, update.Id, message, update, isEdited: update.EditedMessage is not null);
    }

    private static IncomingUpdate? FromCallback(string bot, Update raw, CallbackQuery callback)
    {
        // A callback without its message comes from inline mode, which this platform never enables.
        if (callback.Message is not { } message)
        {
            return null;
        }

        return new IncomingUpdate
        {
            UpdateId = raw.Id,
            Bot = bot,
            ChatId = message.Chat.Id,
            IsGroup = InGroup(message.Chat),
            TelegramUserId = callback.From.Id,
            Kind = IncomingKind.Callback,
            At = DateTimeOffset.UtcNow,
            Username = callback.From.Username,
            Language = callback.From.LanguageCode,
            FirstName = callback.From.FirstName,
            LastName = callback.From.LastName,
            MessageId = message.MessageId,
            Callback = new IncomingCallback(callback.Id, callback.Data ?? string.Empty, message.MessageId),
        };
    }

    private static IncomingUpdate FromMessage(string bot, int updateId, Message message, Update raw, bool isEdited)
    {
        string? text = message.Text ?? message.Caption;
        IReadOnlyList<IncomingPhoto> photos = Photos(message);
        IncomingDocument? document = Document(message);

        return new IncomingUpdate
        {
            UpdateId = updateId,
            Bot = bot,
            ChatId = message.Chat.Id,
            IsGroup = InGroup(message.Chat),
            TelegramUserId = message.From?.Id ?? message.Chat.Id,
            Kind = Kind(message, text, photos, document),
            At = new DateTimeOffset(message.Date, TimeSpan.Zero),
            Username = message.From?.Username,
            Language = message.From?.LanguageCode,
            FirstName = message.From?.FirstName,
            LastName = message.From?.LastName,
            MessageId = message.MessageId,
            IsEdited = isEdited,
            Text = text,
            Command = ParseCommand(message.Text),
            Photos = photos,
            MediaGroupId = message.MediaGroupId,
            Document = document,
            Contact = Contact(message),
            SharedUsers = SharedUsers(message),
            WebAppData = message.WebAppData is { } sent ? new IncomingWebAppData(sent.Data, sent.ButtonText) : null,
        };
    }

    /// <summary>Anything that is not one person's own chat with the bot: a group, a supergroup, a channel.</summary>
    private static bool InGroup(Chat chat) => chat.Type != ChatType.Private;

    private static IncomingKind Kind(Message message, string? text, IReadOnlyList<IncomingPhoto> photos, IncomingDocument? document)
    {
        if (photos.Count > 0)
        {
            return IncomingKind.Photo;
        }

        if (message.Contact is not null)
        {
            return IncomingKind.Contact;
        }

        if (message.UsersShared is { Users.Length: > 0 })
        {
            return IncomingKind.SharedUser;
        }

        if (message.WebAppData is not null)
        {
            return IncomingKind.WebAppData;
        }

        if (document is not null)
        {
            return IncomingKind.Document;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return IncomingKind.Unknown;
        }

        return ParseCommand(message.Text) is null ? IncomingKind.Text : IncomingKind.Command;
    }

    /// <summary>The largest size of each photo, plus an image sent as a file — the platform treats both as a photo.</summary>
    private static IReadOnlyList<IncomingPhoto> Photos(Message message)
    {
        if (message.Photo is { Length: > 0 } sizes)
        {
            PhotoSize largest = sizes.MaxBy(static size => (long)size.Width * size.Height)!;
            return [new IncomingPhoto(largest.FileId, largest.FileUniqueId, largest.Width, largest.Height, largest.FileSize ?? 0)];
        }

        if (message.Document is { } file && IsImage(file.MimeType, file.FileName))
        {
            return [new IncomingPhoto(file.FileId, file.FileUniqueId, 0, 0, file.FileSize ?? 0)];
        }

        return [];
    }

    private static IncomingDocument? Document(Message message) =>
        message.Document is { } file
            ? new IncomingDocument(file.FileId, file.FileUniqueId, file.FileName, file.MimeType, file.FileSize ?? 0)
            : null;

    /// <summary>Who was chosen in Telegram's picker: the account always, the name and username when the button asked for them.</summary>
    private static IReadOnlyList<IncomingSharedUser> SharedUsers(Message message) =>
        message.UsersShared is { Users.Length: > 0 } shared
            ? [.. shared.Users.Select(static user => new IncomingSharedUser(user.UserId, user.FirstName, user.LastName, user.Username))]
            : [];

    private static IncomingContact? Contact(Message message) =>
        message.Contact is { } contact
            ? new IncomingContact(contact.PhoneNumber, contact.FirstName, contact.LastName, contact.UserId)
            : null;

    private static bool IsImage(string? mimeType, string? fileName)
    {
        if (mimeType is not null && ImageMimeTypes.Contains(mimeType, StringComparer.OrdinalIgnoreCase))
        {
            return true;
        }

        // Some clients send photos as files without a media type; the extension is then all there is to go on.
        string extension = Path.GetExtension(fileName ?? string.Empty);
        return extension is ".jpg" or ".jpeg" or ".png" or ".heic" or ".heif" or ".webp"
            or ".JPG" or ".JPEG" or ".PNG" or ".HEIC" or ".HEIF" or ".WEBP";
    }

    /// <summary>
    /// <c>/start deep-link</c> and <c>/help@ibk_bot</c>. A caption is never a command: only a message that begins with
    /// a slash is, so a receipt captioned "/24 цемент" stays a photo with a caption.
    /// </summary>
    internal static IncomingCommand? ParseCommand(string? text)
    {
        if (text is null || text.Length < 2 || text[0] != '/')
        {
            return null;
        }

        int space = text.IndexOf(' ', StringComparison.Ordinal);
        string head = space < 0 ? text[1..] : text[1..space];
        int at = head.IndexOf('@', StringComparison.Ordinal);
        if (at >= 0)
        {
            head = head[..at];
        }

        if (head.Length == 0 || !head.All(static character => char.IsAsciiLetterOrDigit(character) || character == '_'))
        {
            return null;
        }

        string? argument = space < 0 ? null : text[(space + 1)..].Trim();
        return new IncomingCommand(head.ToLowerInvariant(), string.IsNullOrEmpty(argument) ? null : argument);
    }
}
