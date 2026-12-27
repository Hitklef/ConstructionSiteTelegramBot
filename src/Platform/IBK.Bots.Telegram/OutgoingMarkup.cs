using IBK.Bots.Core.Abstractions.Telegram;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;
using PlatformInlineKeyboard = IBK.Bots.Core.Abstractions.Telegram.InlineKeyboard;
using PlatformReplyKeyboard = IBK.Bots.Core.Abstractions.Telegram.ReplyKeyboard;

namespace IBK.Bots.Telegram;

/// <summary>The other half of the border: what the platform wants to say, spelled the way Telegram expects it.</summary>
internal static class OutgoingMarkup
{
    /// <summary>The request id Telegram echoes in users_shared; the platform asks for one person at a time, so one id is enough.</summary>
    private const int SharedUserRequestId = 1;

    public static ParseMode Mode(OutgoingMessage message) => message.Html ? ParseMode.Html : ParseMode.None;

    public static LinkPreviewOptions Preview(OutgoingMessage message) => new() { IsDisabled = !message.LinkPreview };

    public static ReplyParameters? Reply(OutgoingMessage message) =>
        message.ReplyToMessageId is { } messageId
            ? new ReplyParameters { MessageId = messageId, AllowSendingWithoutReply = true }
            : null;

    /// <summary>Telegram cuts nothing itself: a message over the limit is refused, so the platform trims it instead.</summary>
    public static string Trim(string text) =>
        text.Length <= OutgoingMessage.MaxLength ? text : text[..(OutgoingMessage.MaxLength - 1)] + "…";

    public static ReplyMarkup? Markup(OutgoingMessage message)
    {
        if (message.InlineKeyboard is { } inline)
        {
            return Inline(inline);
        }

        return message.ReplyKeyboard is { } reply ? Reply(reply) : null;
    }

    /// <summary>Only an inline keyboard may be attached to an edit; a bottom keyboard belongs to the chat, not a message.</summary>
    public static InlineKeyboardMarkup? InlineOnly(OutgoingMessage message) =>
        message.InlineKeyboard is { } inline ? Inline(inline) : null;

    private static InlineKeyboardMarkup Inline(PlatformInlineKeyboard keyboard) =>
        new(keyboard.Rows.Select(static row => row.Select(static button => Button(button))));

    /// <summary>
    /// A web-app button opens the Mini App and sends nothing back; every other button is a callback. The two cannot be
    /// one button, and Telegram refuses a button that is neither — so the decision is made here, once, rather than at
    /// each of the places that build a keyboard.
    /// </summary>
    private static InlineKeyboardButton Button(InlineButton button) =>
        button.OpensWebApp
            ? InlineKeyboardButton.WithWebApp(button.Caption, new WebAppInfo { Url = button.WebAppUrl! })
            : InlineKeyboardButton.WithCallbackData(button.Caption, button.CallbackData);

    private static ReplyMarkup Reply(PlatformReplyKeyboard keyboard)
    {
        if (keyboard.Remove)
        {
            return new ReplyKeyboardRemove();
        }

        return new ReplyKeyboardMarkup(keyboard.Rows.Select((row, index) =>
            row.Select((caption, column) => keyboard.WebApps.TryGetValue(caption, out string? url)
                // Opens a page of the Mini App; what the page sends back is a web_app_data message, translated to
                // IncomingKind.WebAppData. The caption never comes back on its own.
                ? KeyboardButton.WithWebApp(caption, new WebAppInfo { Url = url })
                : index == 0 && column == 0 && keyboard.RequestUser
                // The first button opens Telegram's own picker (one person, with the name and username the picker
                // shows); what comes back is a users_shared message, translated to IncomingKind.SharedUser.
                ? KeyboardButton.WithRequestUsers(caption, new KeyboardButtonRequestUsers
                {
                    RequestId = SharedUserRequestId,
                    MaxQuantity = 1,
                    RequestName = true,
                    RequestUsername = true,
                })
                : new KeyboardButton(caption)
                {
                    // Only the first button may ask for the contact: Telegram sends the person's own number back, which
                    // is the whole of the platform's onboarding (part 08).
                    RequestContact = keyboard.RequestContact && index == 0 && column == 0,
                })))
        {
            IsPersistent = true,
            ResizeKeyboard = true,
            OneTimeKeyboard = false,
        };
    }
}
