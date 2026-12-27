using System.Runtime.CompilerServices;
using System.Threading.Channels;
using IBK.Bots.Core.Abstractions.Telegram;

namespace IBK.Bots.Testing;

/// <summary>One message the platform tried to send.</summary>
/// <param name="ChatId">Where it went.</param>
/// <param name="Message">What it said.</param>
/// <param name="At">When the transport was asked.</param>
public sealed record SentMessage(long ChatId, OutgoingMessage Message, DateTimeOffset At);

/// <summary>One document the platform sent, with the bytes that went out (part 19).</summary>
/// <param name="ChatId">Where it went.</param>
/// <param name="Document">Its name, type and where it came from.</param>
/// <param name="Content">The bytes, read from the path — empty when it was sent by a Telegram id.</param>
/// <param name="At">When.</param>
public sealed record SentDocument(long ChatId, OutgoingDocument Document, byte[] Content, DateTimeOffset At);

/// <summary>
/// Telegram, without Telegram (ARCHITECTURE §1, plan/07 §7). Updates are pushed in and come out of
/// <see cref="ReceiveAsync"/> exactly as the polling loop would deliver them; everything sent is recorded with the
/// moment it was sent, which is what makes the outbox's pacing testable without waiting for real seconds. A test can
/// make any send fail — blocked, refused, unreachable — because those three are the cases the outbox reasons about
/// and none of them can be produced with a real token.
/// </summary>
public sealed class FakeTelegramTransport(string bot = "main") : ITelegramTransport
{
    private int _downloads;

    private readonly Channel<IncomingUpdate> _incoming = Channel.CreateUnbounded<IncomingUpdate>();
    private readonly List<SentMessage> _sent = [];
    private readonly List<SentMessage> _edited = [];
    private readonly List<SentMessage> _invalid = [];
    private readonly List<SentDocument> _documents = [];
    private readonly List<string> _answered = [];
    private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    public string Bot { get; } = bot;

    /// <summary>Everything the platform asked to send, in order.</summary>
    public IReadOnlyList<SentMessage> Sent
    {
        get
        {
            lock (_gate)
            {
                return [.. _sent];
            }
        }
    }

    /// <summary>
    /// The messages that replaced one already on the phone, rather than joining it. They are in <see cref="Sent"/>
    /// too — a test that only asks "what is on screen?" should not care how it got there — but a test about
    /// UI_KIT §1.5, where one action leaves one message, has to be able to tell the two apart.
    /// </summary>
    public IReadOnlyList<SentMessage> Edited
    {
        get
        {
            lock (_gate)
            {
                return [.. _edited];
            }
        }
    }

    /// <summary>The callback ids that were answered — the one-second rule of UI_KIT §3.</summary>
    public IReadOnlyList<string> Answered
    {
        get
        {
            lock (_gate)
            {
                return [.. _answered];
            }
        }
    }

    /// <summary>What a send should return; the default is success with an increasing message id.</summary>
    public Func<long, OutgoingMessage, SendResult>? OnSend { get; set; }

    /// <summary>Thrown by the polling loop on its next turn; how a test makes a bot's loop die.</summary>
    public Exception? PollFailure { get; set; }

    /// <summary>Thrown by <see cref="PrepareAsync"/>; how a test makes a token invalid.</summary>
    public Exception? PrepareFailure { get; set; }

    public int PrepareCalls { get; private set; }

    /// <summary>The bot's own Telegram id, as <c>getMe</c> would report it.</summary>
    public long TelegramBotId { get; init; } = 4242;

    /// <summary>Hands one update to the polling loop.</summary>
    public void Deliver(IncomingUpdate update) => _incoming.Writer.TryWrite(update);

    /// <summary>Ends the stream, as a cancelled poll would.</summary>
    public void Complete() => _incoming.Writer.TryComplete();

    public async IAsyncEnumerable<IncomingUpdate> ReceiveAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (PollFailure is { } failure)
        {
            PollFailure = null;
            await Task.Yield();
            throw failure;
        }

        await foreach (IncomingUpdate update in _incoming.Reader.ReadAllAsync(cancellationToken))
        {
            yield return update;
        }
    }

    public Task<SendResult> SendAsync(long chatId, OutgoingMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        lock (_gate)
        {
            // What the real transport refuses is refused here too, and never reaches the chat: until 2026-09-28 this
            // fake sent a message with both keyboards, and two screens that Telegram never showed passed every test.
            if (!message.IsValid)
            {
                _invalid.Add(new SentMessage(chatId, message, DateTimeOffset.UtcNow));
                return Task.FromResult(SendResult.Refused("a message may carry a bottom keyboard or inline buttons, not both"));
            }

            _sent.Add(new SentMessage(chatId, message, DateTimeOffset.UtcNow));
            return Task.FromResult(OnSend?.Invoke(chatId, message) ?? SendResult.Sent(_sent.Count));
        }
    }

    /// <summary>The messages the transport refused to send because Telegram would have: both keyboards on one.</summary>
    public IReadOnlyList<SentMessage> Invalid
    {
        get
        {
            lock (_gate)
            {
                return [.. _invalid];
            }
        }
    }

    public Task<SendResult> EditAsync(long chatId, int messageId, OutgoingMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        // As Telegram edits: only the buttons under a message can change with it; a bottom keyboard belongs to the chat.
        OutgoingMessage edit = message with { ReplyKeyboard = null };
        lock (_gate)
        {
            _edited.Add(new SentMessage(chatId, edit, DateTimeOffset.UtcNow));
        }

        return SendAsync(chatId, edit, cancellationToken);
    }

    /// <summary>
    /// Every document the platform sent, with the bytes it sent (part 19). A test about a rendered report wants two
    /// things: that the file went to the right chat under a readable name, and — the second time — that it was sent
    /// by the id Telegram gave back rather than rendered again.
    /// </summary>
    public IReadOnlyList<SentDocument> Documents
    {
        get
        {
            lock (_gate)
            {
                return [.. _documents];
            }
        }
    }

    public Task<DocumentResult> SendDocumentAsync(long chatId, OutgoingDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);

        byte[] content = document.Path is { } path && File.Exists(path) ? File.ReadAllBytes(path) : [];
        lock (_gate)
        {
            _documents.Add(new SentDocument(chatId, document, content, DateTimeOffset.UtcNow));

            // Telegram gives an uploaded file an id; the same file sent again by that id keeps it.
            string fileId = document.TelegramFileId ?? $"doc-{_documents.Count}";
            return Task.FromResult(new DocumentResult(SendResult.Sent(_sent.Count + _documents.Count), fileId, fileId + "-u"));
        }
    }

    public Task AnswerCallbackAsync(string callbackId, string? toast = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _answered.Add(toast is null ? callbackId : $"{callbackId}:{toast}");
        }

        return Task.CompletedTask;
    }

    public Task TypingAsync(long chatId, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>How many downloads the platform asked for — an oversize photo must never cause one (SECURITY §4).</summary>
    public int Downloads => Volatile.Read(ref _downloads);

    /// <summary>What Telegram would hand over for a file id: a copy of <paramref name="sourcePath"/> (part 13, a receipt photo).</summary>
    public void Serve(string fileId, string sourcePath)
    {
        lock (_gate)
        {
            _files[fileId] = sourcePath;
        }
    }

    /// <summary>A served file lands in <paramref name="directory"/> as Telegram's would; an unknown id is "Telegram did not hand it over".</summary>
    public Task<DownloadedFile?> DownloadAsync(string fileId, string directory, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _downloads);
        string? source;
        lock (_gate)
        {
            source = _files.GetValueOrDefault(fileId);
        }

        if (source is null)
        {
            return Task.FromResult<DownloadedFile?>(null);
        }

        Directory.CreateDirectory(directory);
        string target = Path.Combine(directory, fileId + Path.GetExtension(source));
        File.Copy(source, target, overwrite: true);
        return Task.FromResult<DownloadedFile?>(new DownloadedFile(fileId, fileId, target, new FileInfo(target).Length));
    }

    /// <summary>What a test's <c>t.me</c> links are built from; set before a screen that draws one is asked for.</summary>
    public string? Username { get; set; } = "ibk_test_bot";

    /// <summary>Every link this fake hands out is distinct, so a test can tell a fresh one from a repeated one.</summary>
    public List<(long ChatId, DateTimeOffset? ExpiresAt)> InviteLinks { get; } = [];

    public Task<string?> CreateInviteLinkAsync(long chatId, DateTimeOffset? expiresAt = null, CancellationToken cancellationToken = default)
    {
        InviteLinks.Add((chatId, expiresAt));
        return Task.FromResult<string?>($"https://t.me/+fake{InviteLinks.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
    }

    public Task<string?> DisplayNameAsync(long telegramUserId, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);

    public Task<long?> PrepareAsync(CancellationToken cancellationToken = default)
    {
        PrepareCalls++;
        return PrepareFailure is { } failure ? Task.FromException<long?>(failure) : Task.FromResult<long?>(TelegramBotId);
    }
}

/// <summary>The catalogue of fake transports; one per bot instance, exactly like the real one.</summary>
public sealed class FakeTelegramTransports(params FakeTelegramTransport[] transports) : ITelegramTransports
{
    private readonly Dictionary<string, FakeTelegramTransport> _transports =
        transports.ToDictionary(static transport => transport.Bot, StringComparer.Ordinal);

    public IReadOnlyList<string> Names => [.. _transports.Keys];

    public ITelegramTransport? Find(string bot) => _transports.GetValueOrDefault(bot);

    /// <summary>The fake behind a name, for assertions.</summary>
    public FakeTelegramTransport this[string bot] => _transports[bot];
}

/// <summary>Updates as a person would send them, so a test says what happened rather than how to build a record.</summary>
public static class TestUpdates
{
    private static int _next = 1000;

    public static IncomingUpdate Text(string text, long chatId = 100, long telegramUserId = 100, string bot = "main") =>
        New(IncomingKind.Text, chatId, telegramUserId, bot) with { Text = text };

    /// <summary><c>/start</c> and its siblings, already split the way the transport splits them.</summary>
    public static IncomingUpdate Command(string name, string? argument = null, long chatId = 100, long telegramUserId = 100, string bot = "main") =>
        New(IncomingKind.Command, chatId, telegramUserId, bot) with
        {
            Text = argument is null ? "/" + name : $"/{name} {argument}",
            Command = new IncomingCommand(name, argument),
        };

    /// <summary>
    /// A shared contact. <paramref name="owner"/> is the account the card belongs to: the sender's own id when they
    /// pressed the button, somebody else's when they forwarded a card from their address book.
    /// </summary>
    public static IncomingUpdate Contact(
        string phone,
        long? owner,
        long chatId = 100,
        long telegramUserId = 100,
        string bot = "main",
        string firstName = "Петро",
        string? lastName = "Прораб") =>
        New(IncomingKind.Contact, chatId, telegramUserId, bot) with
        {
            Contact = new IncomingContact(phone, firstName, lastName, owner),
        };

    /// <summary>A person chosen in Telegram's picker (the request_users button): the account and the name the picker shows.</summary>
    public static IncomingUpdate SharedUser(
        long sharedUserId,
        string? firstName,
        string? lastName,
        string? username,
        long chatId = 100,
        long telegramUserId = 100,
        string bot = "main") =>
        New(IncomingKind.SharedUser, chatId, telegramUserId, bot) with
        {
            SharedUsers = [new IncomingSharedUser(sharedUserId, firstName, lastName, username)],
        };

    /// <summary>What a Mini App form sent back into the chat (<c>sendData</c> from a page a keyboard button opened).</summary>
    public static IncomingUpdate WebAppData(string data, string buttonText = "form", long chatId = 100, long telegramUserId = 100, string bot = "main") =>
        New(IncomingKind.WebAppData, chatId, telegramUserId, bot) with
        {
            WebAppData = new IncomingWebAppData(data, buttonText),
        };

    public static IncomingUpdate Photo(string fileId, long chatId = 100, long telegramUserId = 100, string? mediaGroupId = null, string bot = "main") =>
        New(IncomingKind.Photo, chatId, telegramUserId, bot) with
        {
            Photos = [new IncomingPhoto(fileId, fileId, 800, 600, 1024)],
            MediaGroupId = mediaGroupId,
        };

    /// <summary>A file sent as a file — a resource sheet, say; the transport must have been given the id to serve.</summary>
    public static IncomingUpdate Document(string fileId, string fileName, string mimeType, long size, long chatId = 100, long telegramUserId = 100, string bot = "main") =>
        New(IncomingKind.Document, chatId, telegramUserId, bot) with
        {
            Document = new IncomingDocument(fileId, fileId, fileName, mimeType, size),
        };

    /// <summary>
    /// A press on an inline button. <paramref name="messageId"/> is the message the button is under: a press on a step's
    /// own button (<c>co:step</c>) counts only under the screen that is on the phone now, so a test pressing one passes
    /// the id the engine remembered; without it, the press is under a message of its own, as a forged one would be.
    /// </summary>
    public static IncomingUpdate Callback(string data, long chatId = 100, long telegramUserId = 100, string bot = "main", int? messageId = null)
    {
        IncomingUpdate update = New(IncomingKind.Callback, chatId, telegramUserId, bot);
        int under = messageId ?? update.MessageId;
        return update with { MessageId = under, Callback = new IncomingCallback($"cb-{update.UpdateId}", data, under) };
    }

    private static IncomingUpdate New(IncomingKind kind, long chatId, long telegramUserId, string bot)
    {
        int id = Interlocked.Increment(ref _next);
        return new IncomingUpdate
        {
            UpdateId = id,
            Bot = bot,
            ChatId = chatId,
            TelegramUserId = telegramUserId,
            Kind = kind,
            At = DateTimeOffset.UtcNow,
            MessageId = id,
        };
    }
}
