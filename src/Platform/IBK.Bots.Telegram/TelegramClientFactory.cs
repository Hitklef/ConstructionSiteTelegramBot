using IBK.Bots.Core.Abstractions.Configuration;
using Telegram.Bot;

namespace IBK.Bots.Telegram;

/// <summary>
/// The Telegram clients of each bot instance (ARCHITECTURE §1: this project is transport and nothing else) — two per
/// bot: one for everything the platform sends, and one for the long poll. They are created once and kept, because
/// each owns an <see cref="HttpClient"/> and a connection pool; a bot without a token, or one that is switched off,
/// has no client at all, and asking for it says so instead of failing deep inside a call.
/// </summary>
public sealed class TelegramClientFactory(IBotInstanceCatalog bots) : IDisposable
{
    /// <summary>Every call to Telegram has a deadline; nothing waits forever (SECURITY §4).</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    private readonly Dictionary<(string Instance, bool Polling), ITelegramBotClient> _clients = [];
    private readonly List<HttpClient> _httpClients = [];
    private readonly Lock _gate = new();
    private bool _disposed;

    /// <summary>
    /// The deadline of a long poll. Telegram holds <c>getUpdates</c> open for <c>Polling:TimeoutSeconds</c> on purpose
    /// when there is nothing to deliver, so the client waits that long plus an ordinary request's deadline. With one
    /// client and one 30-second deadline for both — what part 07 shipped — every quiet poll ended at the second the
    /// deadline did: "Bot API Request timed out", a restart and two lines in the monitoring group every half minute,
    /// which is what the first evening on the server showed.
    /// </summary>
    public static TimeSpan PollingTimeout(PollingOptions polling)
    {
        ArgumentNullException.ThrowIfNull(polling);
        return TimeSpan.FromSeconds(Math.Max(0, polling.TimeoutSeconds)) + RequestTimeout;
    }

    /// <summary>The client a bot sends with, or <see langword="null"/> when that bot is disabled or has no token.</summary>
    public ITelegramBotClient? Find(string instance) => Find(instance, polling: false);

    /// <summary>The client a bot polls with: the same token, a deadline that outlasts the long poll (<see cref="PollingTimeout"/>).</summary>
    public ITelegramBotClient? FindForPolling(string instance) => Find(instance, polling: true);

    private ITelegramBotClient? Find(string instance, bool polling)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_gate)
        {
            if (_clients.TryGetValue((instance, polling), out ITelegramBotClient? existing))
            {
                return existing;
            }

            if (!bots.Names.Contains(instance, StringComparer.Ordinal))
            {
                return null;
            }

            BotInstanceOptions options = bots.Resolve(instance);
            if (!options.Enabled || string.IsNullOrWhiteSpace(options.Token))
            {
                return null;
            }

            HttpClient http = new() { Timeout = polling ? PollingTimeout(options.Polling) : RequestTimeout };
            _httpClients.Add(http);
            TelegramBotClient client = new(options.Token, http);
            _clients[(instance, polling)] = client;
            return client;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (HttpClient http in _httpClients)
            {
                http.Dispose();
            }

            _httpClients.Clear();
            _clients.Clear();
        }
    }
}
