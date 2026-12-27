namespace IBK.Bots.Core.Abstractions.Telegram;

/// <summary>
/// Everything the platform can say in one message. The UI kit of part 08 renders its screens into this record, the
/// outbox stores it as its payload, and the transport is the only code that knows how Telegram spells any of it.
/// </summary>
/// <param name="Text">What the person reads; already localised and already formatted.</param>
public sealed record OutgoingMessage(string Text)
{
    /// <summary>Telegram's own limit; the transport cuts rather than refuses, because a cut message still helps.</summary>
    public const int MaxLength = 4096;

    /// <summary>Whether <see cref="Text"/> carries Telegram's HTML subset (<c>&lt;b&gt;</c>, <c>&lt;code&gt;</c>).</summary>
    public bool Html { get; init; }

    /// <summary>The bottom keyboard to show; <see langword="null"/> leaves the one already on screen.</summary>
    public ReplyKeyboard? ReplyKeyboard { get; init; }

    /// <summary>The buttons under this message; a message may have one or the other, not both.</summary>
    public InlineKeyboard? InlineKeyboard { get; init; }

    /// <summary>Quote the person's own message, so an answer that arrives late is still readable.</summary>
    public int? ReplyToMessageId { get; init; }

    /// <summary>Link previews are noise in a work chat; they are off unless a message is about the link.</summary>
    public bool LinkPreview { get; init; }

    /// <summary>Whether this message may be sent at all — a message with both keyboards is a programming error.</summary>
    public bool IsValid => ReplyKeyboard is null || InlineKeyboard is null;
}

/// <summary>
/// The bottom keyboard (UI_KIT §3): navigation and the choices of the current step, persistent and resized.
/// <see cref="Remove"/> takes it away — the only way to stop an old keyboard from being pressed again.
/// </summary>
public sealed record ReplyKeyboard(IReadOnlyList<IReadOnlyList<string>> Rows, bool Remove = false)
{
    public static ReplyKeyboard Removed { get; } = new([], Remove: true);

    public static ReplyKeyboard OneButton(string caption) => new([[caption]]);

    /// <summary>
    /// The first button asks the person to share their own phone number (onboarding, part 08). Telegram offers this
    /// only on a bottom keyboard in a private chat, and only the person's own contact comes back — which is why the
    /// platform asks for it this way rather than asking somebody to type a number.
    /// </summary>
    public bool RequestContact { get; init; }

    /// <summary>
    /// The first button opens Telegram's own picker of contacts and chats (<c>request_users</c>), and the person
    /// chosen comes back as <see cref="IncomingKind.SharedUser"/> — the admin panel's way of adding somebody who is
    /// already on Telegram without typing anything (2026-10-06). Private chats only, like <see cref="RequestContact"/>.
    /// </summary>
    public bool RequestUser { get; init; }

    /// <summary>
    /// The buttons that open a page of the Mini App rather than sending their caption back, by caption (plan/20,
    /// 2026-10-06). Such a page may answer into the chat with <see cref="IncomingKind.WebAppData"/>; the caption
    /// itself never arrives.
    /// </summary>
    public IReadOnlyDictionary<string, string> WebApps { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>
    /// The keyboard as the phone shows it, in one string: two keyboards with the same signature look and answer the
    /// same. A bottom keyboard stays until another replaces it, so one the phone already has is not sent again.
    /// </summary>
    public string Signature =>
        Remove
            ? "-"
            : (RequestContact ? "contact|" : RequestUser ? "user|" : "keys|")
              + string.Join('\u001e', Rows.Select(row => string.Join('\u001f', row.Select(caption => WebApps.TryGetValue(caption, out string? url) ? caption + '\u001d' + url : caption))));
}

/// <summary>The buttons under a message: actions on that record and everything asynchronous (UI_KIT §3).</summary>
public sealed record InlineKeyboard(IReadOnlyList<IReadOnlyList<InlineButton>> Rows)
{
    public static InlineKeyboard OneButton(string caption, string callbackData) =>
        new([[new InlineButton(caption, callbackData)]]);

    /// <summary>One row per button — the shape a list of decisions takes.</summary>
    public static InlineKeyboard Column(IEnumerable<InlineButton> buttons) =>
        new([.. buttons.Select(static button => (IReadOnlyList<InlineButton>)[button])]);

    public IEnumerable<InlineButton> Buttons => Rows.SelectMany(static row => row);
}

/// <summary>One inline button: what it says and what comes back when it is pressed.</summary>
/// <param name="Caption">What the person reads.</param>
/// <param name="CallbackData">The payload of <see cref="Telegram.CallbackData"/>, at most 64 bytes.</param>
/// <param name="WebAppUrl">
/// Set instead of <paramref name="CallbackData"/> to open the Mini App (part 20). Nothing comes back through the bot
/// when it is pressed — Telegram opens the page and the page talks to the server itself — so a web-app button is
/// never a decision, only a way in.
/// </param>
public sealed record InlineButton(string Caption, string CallbackData, string? WebAppUrl = null)
{
    /// <summary>A button that opens a page of the Mini App rather than sending anything back.</summary>
    public static InlineButton WebApp(string caption, string url) => new(caption, string.Empty, url);

    public bool OpensWebApp => WebAppUrl is { Length: > 0 };
}
