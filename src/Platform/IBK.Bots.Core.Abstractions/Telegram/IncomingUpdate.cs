namespace IBK.Bots.Core.Abstractions.Telegram;

/// <summary>What arrived — the platform's own vocabulary, not Telegram's (plan/07 §2: a hard boundary).</summary>
public enum IncomingKind
{
    /// <summary>Something the platform does not act on (a service message, an unsupported media type).</summary>
    Unknown = 0,

    /// <summary>Plain text, including a reply-keyboard caption.</summary>
    Text = 1,

    /// <summary>Text that began with a slash: <see cref="IncomingUpdate.Command"/> is filled.</summary>
    Command = 2,

    /// <summary>One or more photos; an album arrives as one update when the handler collects media groups.</summary>
    Photo = 3,

    /// <summary>A file; images sent as files are <see cref="Photo"/> instead.</summary>
    Document = 4,

    /// <summary>A shared contact — how a person proves their phone number.</summary>
    Contact = 5,

    /// <summary>An inline button press; <see cref="IncomingUpdate.Callback"/> is filled.</summary>
    Callback = 6,

    /// <summary>
    /// A person chosen in Telegram's own picker (the <c>request_users</c> button of a bottom keyboard);
    /// <see cref="IncomingUpdate.SharedUsers"/> is filled. Telegram hands over the account and the name it shows,
    /// never the phone — that comes only with a contact card.
    /// </summary>
    SharedUser = 7,

    /// <summary>
    /// What a Mini App page sent back into the chat (<c>Telegram.WebApp.sendData</c> from a page opened by a
    /// <c>web_app</c> button of the bottom keyboard); <see cref="IncomingUpdate.WebAppData"/> is filled. The page
    /// closes itself as it sends, so this is the only thing the chat ever hears from a form (plan/20, 2026-10-06).
    /// </summary>
    WebAppData = 8,
}

/// <summary>
/// One update as the platform sees it (plan/07 §5). The transport translates Telegram's own payload into this record
/// and nothing else in the solution ever sees a <c>Telegram.Bot</c> type — which is what makes the transport
/// replaceable and <c>Core.Abstractions</c> free of package dependencies (ARCHITECTURE §1).
/// </summary>
public sealed record IncomingUpdate
{
    /// <summary>Telegram's own update id; unique per bot and the key of the dedup table.</summary>
    public required long UpdateId { get; init; }

    /// <summary>The bot instance that received it (<c>main</c>), not Telegram's numeric bot id.</summary>
    public required string Bot { get; init; }

    /// <summary>The chat the answer goes to; the unit of ordering.</summary>
    public required long ChatId { get; init; }

    /// <summary>The Telegram account that sent it; the unit of the flood guard.</summary>
    public required long TelegramUserId { get; init; }

    public required IncomingKind Kind { get; init; }

    /// <summary>When Telegram says it was sent.</summary>
    public required DateTimeOffset At { get; init; }

    public string? Username { get; init; }

    /// <summary>The Telegram client's language tag (<c>uk</c>, <c>en-GB</c>), before the person is known.</summary>
    public string? Language { get; init; }

    public string? FirstName { get; init; }

    public string? LastName { get; init; }

    /// <summary>The message this update is about — the one to reply to, or the one a callback sits under.</summary>
    public int MessageId { get; init; }

    /// <summary>An edit of a message the person already sent; handlers usually treat it as a correction.</summary>
    public bool IsEdited { get; init; }

    /// <summary>
    /// Whether the chat is a group, a supergroup or a channel rather than a person's own chat with the bot. The
    /// platform talks to people in private chats only (SECURITY §4); the one group it knows is the monitoring group,
    /// which it writes to and never reads from (plan/06 §4) — except <c>/chatid</c>, the command that exists to be
    /// typed there.
    /// </summary>
    public bool IsGroup { get; init; }

    /// <summary>Message text or photo caption; never <see langword="null"/> for <see cref="IncomingKind.Text"/>.</summary>
    public string? Text { get; init; }

    public IncomingCommand? Command { get; init; }

    /// <summary>The photos of this update, largest size per photo, in the order they were sent.</summary>
    public IReadOnlyList<IncomingPhoto> Photos { get; init; } = [];

    /// <summary>Telegram's album id; several updates share it (plan/07 §4: collected for 1.5 s).</summary>
    public string? MediaGroupId { get; init; }

    public IncomingDocument? Document { get; init; }

    public IncomingContact? Contact { get; init; }

    /// <summary>The people chosen in Telegram's picker; empty unless <see cref="Kind"/> is <see cref="IncomingKind.SharedUser"/>.</summary>
    public IReadOnlyList<IncomingSharedUser> SharedUsers { get; init; } = [];

    /// <summary>What a Mini App page sent back; set only when <see cref="Kind"/> is <see cref="IncomingKind.WebAppData"/>.</summary>
    public IncomingWebAppData? WebAppData { get; init; }

    public IncomingCallback? Callback { get; init; }

    /// <summary>
    /// The id everything this update causes is logged, queued and audited under (plan/06 §4). The transport leaves it
    /// empty; the dispatcher sets it once, when it accepts the update, and it then travels with every asynchronous
    /// step of handling it.
    /// </summary>
    public Guid CorrelationId { get; init; }

    /// <summary>
    /// When several updates were merged into this one because they are an album, the ids of all of them — so the
    /// dispatcher can record every one of them as handled. Empty for an ordinary update.
    /// </summary>
    public IReadOnlyList<long> AlbumUpdateIds { get; init; } = [];

    /// <summary>The name to write in a log line when the person is not in the directory yet.</summary>
    public string Describe() =>
        Username is { Length: > 0 } name ? "@" + name : TelegramUserId.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>A slash command as the platform reads it: <c>/start deep-link</c> → <c>start</c> + <c>deep-link</c>.</summary>
/// <param name="Name">Lower-case, without the slash and without the <c>@bot</c> suffix.</param>
/// <param name="Argument">Everything after the first space, trimmed; <see langword="null"/> when there is none.</param>
public sealed record IncomingCommand(string Name, string? Argument);

/// <summary>One photo, at the largest size Telegram offers for it.</summary>
/// <param name="FileId">The id to download with; valid for this bot only.</param>
/// <param name="FileUniqueId">Stable across bots and re-sends — the name of the buffered file and the duplicate key.</param>
/// <param name="Width">Pixels across; 0 for an image that was sent as a file.</param>
/// <param name="Height">Pixels down; 0 for an image that was sent as a file.</param>
/// <param name="Size">Bytes, as Telegram reports them — checked against <c>limits.photo_max_mb</c> before downloading.</param>
public sealed record IncomingPhoto(string FileId, string FileUniqueId, int Width, int Height, long Size);

/// <summary>A file the person sent; an image sent this way is reported as a photo instead.</summary>
/// <param name="FileId">The id to download with.</param>
/// <param name="FileUniqueId">Stable across re-sends.</param>
/// <param name="FileName">What the sender's device called it, when it said.</param>
/// <param name="MimeType">What the sender's device claimed it is — a claim, never a fact (SECURITY §4).</param>
/// <param name="Size">Bytes, as Telegram reports them.</param>
public sealed record IncomingDocument(string FileId, string FileUniqueId, string? FileName, string? MimeType, long Size);

/// <summary>A shared contact. <see cref="TelegramUserId"/> is set only when the person shared their own.</summary>
/// <param name="Phone">As Telegram gives it, with or without a leading plus; normalised by <c>PhoneNumber</c>.</param>
/// <param name="FirstName">First name on the shared card.</param>
/// <param name="LastName">Last name on the shared card, when there is one.</param>
/// <param name="TelegramUserId">The account behind the card, set only when a person shared their own contact.</param>
public sealed record IncomingContact(string Phone, string? FirstName, string? LastName, long? TelegramUserId);

/// <summary>One person from Telegram's picker: the account, and the name and username as the picker had them.</summary>
public sealed record IncomingSharedUser(long TelegramUserId, string? FirstName, string? LastName, string? Username);

/// <summary>
/// What a Mini App page sent back into the chat. Telegram caps it at 4096 bytes and says which button opened the page.
/// The data is whatever the page wrote — a form's values as JSON here — and is read as if the person had typed it:
/// checked field by field, trusted for nothing (SECURITY §5).
/// </summary>
/// <param name="Data">The page's payload, as sent.</param>
/// <param name="ButtonText">The caption of the keyboard button the page was opened with.</param>
public sealed record IncomingWebAppData(string Data, string ButtonText);

/// <summary>An inline button press. Every one of them is answered within a second (UI_KIT §3).</summary>
/// <param name="Id">Telegram's callback query id, needed to answer it.</param>
/// <param name="Data">The raw <c>callback_data</c>; parsed by <see cref="CallbackData"/>, never trusted.</param>
/// <param name="MessageId">The message the button sits under, so the handler can refresh it.</param>
public sealed record IncomingCallback(string Id, string Data, int MessageId);
