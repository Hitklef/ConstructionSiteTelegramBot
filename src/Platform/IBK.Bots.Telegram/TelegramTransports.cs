using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Telegram;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Telegram;

/// <summary>
/// The transports of the configured bots (plan/07 §5). One per enabled instance with a token, created once: each owns
/// an HTTP client, a polling offset and a rate limiter, so asking for the same bot twice must give the same object.
/// A bot that is switched off or has no token simply has no transport, and every caller is written to expect that
/// rather than to discover it inside a call.
/// </summary>
public sealed class TelegramTransports(
    IBotInstanceCatalog bots,
    TelegramClientFactory clients,
    ILoggerFactory loggers) : ITelegramTransports, IDisposable
{
    private readonly Dictionary<string, TelegramTransport> _transports = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private bool _disposed;

    /// <summary>The instances that have a transport, in configuration order.</summary>
    public IReadOnlyList<string> Names => [.. bots.Names.Where(name => Find(name) is not null)];

    public ITelegramTransport? Find(string bot)
    {
        ArgumentNullException.ThrowIfNull(bot);
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_gate)
        {
            if (_transports.TryGetValue(bot, out TelegramTransport? existing))
            {
                return existing;
            }

            if (clients.Find(bot) is not { } client)
            {
                return null;
            }

            BotInstanceOptions options = bots.Resolve(bot);
            TelegramTransport transport = new(
                bot,
                client,
                options.Polling,
                loggers.CreateLogger<TelegramTransports>(),
                clients.FindForPolling(bot));
            _transports[bot] = transport;
            return transport;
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
            foreach (TelegramTransport transport in _transports.Values)
            {
                transport.Dispose();
            }

            _transports.Clear();
        }
    }
}
