namespace IBK.Bots.Core.Abstractions.Telegram;

/// <summary>How a send ended — the three answers the outbox has to tell apart (plan/07 §4).</summary>
public enum SendOutcome
{
    /// <summary>Telegram accepted it; the message id is known.</summary>
    Sent = 0,

    /// <summary>The person blocked the bot or deleted the chat. Retrying will never help and is not a failure of ours.</summary>
    Blocked = 1,

    /// <summary>Telegram refused this particular message (a bad chat id, markup it does not accept). Retrying will not help.</summary>
    Refused = 2,

    /// <summary>Telegram could not be reached, or asked us to slow down and we ran out of patience. Retrying will help.</summary>
    Unavailable = 3,
}

/// <summary>The result of one send: what happened, the message id when there is one, and why not when there is not.</summary>
public sealed record SendResult(SendOutcome Outcome, int? MessageId = null, string? Error = null)
{
    public static SendResult Sent(int messageId) => new(SendOutcome.Sent, messageId);

    public static SendResult Blocked(string error) => new(SendOutcome.Blocked, Error: error);

    public static SendResult Refused(string error) => new(SendOutcome.Refused, Error: error);

    public static SendResult Unavailable(string error) => new(SendOutcome.Unavailable, Error: error);

    public bool IsSent => Outcome == SendOutcome.Sent;
}

/// <summary>
/// A file the platform sends out (plan/19 §4): a rendered report, and in later parts a backup. It is named here
/// rather than in the transport because the name is what a person sees in their downloads folder, and because a
/// document Telegram already holds is sent again by its id — no bytes, no wait, and the same file on every phone.
/// </summary>
/// <param name="FileName">What it is called when it lands: <c>Витрати_01.08-11.09.pdf</c>.</param>
/// <param name="Mime">Its media type.</param>
/// <param name="Path">Where the bytes are, for a file being sent for the first time.</param>
/// <param name="TelegramFileId">Telegram's id, for one it already has; then <see cref="Path"/> is not read.</param>
/// <param name="Caption">The line under it; Telegram allows about a thousand characters.</param>
public sealed record OutgoingDocument(
    string FileName,
    string Mime,
    string? Path = null,
    string? TelegramFileId = null,
    string? Caption = null);

/// <summary>What sending a document gave back: the send's outcome, and Telegram's ids for the file when it worked.</summary>
/// <param name="Send">Sent, refused, blocked or unavailable — the same four answers as a message.</param>
/// <param name="FileId">The id the same file can be re-sent with, without uploading it again.</param>
/// <param name="FileUniqueId">Telegram's stable id for it.</param>
public sealed record DocumentResult(SendResult Send, string? FileId = null, string? FileUniqueId = null)
{
    public bool IsSent => Send.IsSent;
}

/// <summary>A file fetched from Telegram into the photo buffer (SECURITY §4: to disk, never held whole in memory).</summary>
/// <param name="FileId">The id it was fetched with.</param>
/// <param name="FileUniqueId">Telegram's stable id — the file's name on disk.</param>
/// <param name="Path">Where it landed.</param>
/// <param name="Size">Its size in bytes.</param>
public sealed record DownloadedFile(string FileId, string FileUniqueId, string Path, long Size);

/// <summary>
/// Everything one bot can do with Telegram and nothing else (ARCHITECTURE §1: pure transport — no database, no
/// queues, no policy). Every method has a deadline, no method throws for a reason the caller could not act on, and
/// the whole interface is expressed in the platform's own types so that a second messenger would need a second
/// implementation and no other change.
/// </summary>
public interface ITelegramTransport
{
    /// <summary>The bot instance's configuration name (<c>main</c>).</summary>
    string Bot { get; }

    /// <summary>
    /// Long polling (plan/07 §4: no inbound ports). The stream ends only when the token is cancelled; a failure is
    /// thrown to the supervisor, which restarts the loop with backoff, because a polling loop that swallows its own
    /// errors is a bot that goes quiet without anyone noticing.
    /// </summary>
    IAsyncEnumerable<IncomingUpdate> ReceiveAsync(CancellationToken cancellationToken);

    Task<SendResult> SendAsync(long chatId, OutgoingMessage message, CancellationToken cancellationToken = default);

    /// <summary>Replaces a message that is already on screen — how a card is refreshed after a decision.</summary>
    Task<SendResult> EditAsync(long chatId, int messageId, OutgoingMessage message, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends a file the platform made (part 19). It is streamed from disk rather than held in memory, for the same
    /// reason a photo is downloaded to disk, and a document Telegram already has is sent by its id instead.
    /// </summary>
    Task<DocumentResult> SendDocumentAsync(long chatId, OutgoingDocument document, CancellationToken cancellationToken = default);

    /// <summary>Answers a button press (UI_KIT §3: within a second, always, even when the work takes longer).</summary>
    Task AnswerCallbackAsync(string callbackId, string? toast = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// The bot's <c>@username</c>, learned when it introduced itself at start; null until then. It is here because
    /// a <c>t.me/&lt;bot&gt;?start=…</c> link cannot be built without it (part 18), and asking Telegram again for
    /// each link would be asking for something that cannot change while the process is running.
    /// </summary>
    string? Username { get; }

    /// <summary>The "typing…" hint, so a person waiting for an answer can see that one is coming.</summary>
    Task TypingAsync(long chatId, CancellationToken cancellationToken = default);

    /// <summary>Fetches a file into <paramref name="directory"/>; <see langword="null"/> when Telegram will not give it.</summary>
    Task<DownloadedFile?> DownloadAsync(string fileId, string directory, CancellationToken cancellationToken = default);

    /// <summary>
    /// A single-use invite link to a chat the bot administers — the monitoring group a new administrator is sent
    /// (plan/18 §4). A bot cannot add anybody to a group, which is the whole reason this is a link and not an
    /// action; it answers null when Telegram refuses, because an administrator who did not get their link is a
    /// message to send again, not an outage.
    /// </summary>
    /// <param name="chatId">The group. The bot has to be an administrator of it, with the right to invite.</param>
    /// <param name="expiresAt">When the link stops working; null leaves it open until it is used.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<string?> CreateInviteLinkAsync(long chatId, DateTimeOffset? expiresAt = null, CancellationToken cancellationToken = default);

    /// <summary>The display name of a Telegram account the bot can see, or <see langword="null"/>.</summary>
    Task<string?> DisplayNameAsync(long telegramUserId, CancellationToken cancellationToken = default);

    /// <summary>
    /// What the bot does to itself before it starts serving: clears the command menu and resets the menu button, so
    /// people see the reply keyboard and nothing else (plan/07 §4; the Mini App button arrives in part 20). Returns
    /// the bot's own Telegram id when Telegram answered — the proof that the token works.
    /// </summary>
    Task<long?> PrepareAsync(CancellationToken cancellationToken = default);
}

/// <summary>The transports of the configured bot instances; a disabled bot or one without a token has none.</summary>
public interface ITelegramTransports
{
    /// <summary>The instance names that actually have a transport, in configuration order.</summary>
    IReadOnlyList<string> Names { get; }

    ITelegramTransport? Find(string bot);
}
