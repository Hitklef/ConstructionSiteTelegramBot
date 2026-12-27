using IBK.Bots.Core.Abstractions.Telegram;

namespace IBK.Bots.Core.Dispatch;

/// <summary>
/// Which two letters belong to whom (UI_KIT §3). The table is built once, while the host is being composed, and two
/// handlers claiming the same prefix stop the process there and then: a button that could be delivered to either of
/// two modules is a bug that would show up as data written in the wrong place, months later, and a process that
/// refuses to start is a far cheaper way to find out.
/// </summary>
public sealed class CallbackRouter
{
    private readonly Dictionary<string, ICallbackHandler> _handlers = new(StringComparer.Ordinal);

    public CallbackRouter(IEnumerable<ICallbackHandler> handlers)
    {
        ArgumentNullException.ThrowIfNull(handlers);

        foreach (ICallbackHandler handler in handlers)
        {
            if (!CallbackPrefixes.IsKnown(handler.Prefix))
            {
                throw new InvalidOperationException(
                    $"{handler.GetType().Name} claims the callback prefix \"{handler.Prefix}\", which is not in the table of UI_KIT §3.");
            }

            if (_handlers.TryGetValue(handler.Prefix, out ICallbackHandler? taken))
            {
                throw new InvalidOperationException(
                    $"The callback prefix \"{handler.Prefix}\" is claimed by {taken.GetType().Name} and by {handler.GetType().Name}; a button belongs to one of them.");
            }

            _handlers[handler.Prefix] = handler;
        }
    }

    /// <summary>The prefixes that have a handler, for the composition test and the startup log.</summary>
    public IReadOnlyList<string> Prefixes => [.. _handlers.Keys.Order(StringComparer.Ordinal)];

    public ICallbackHandler? Find(string? prefix) => prefix is null ? null : _handlers.GetValueOrDefault(prefix);

    /// <summary>
    /// The handler of this press, or <see langword="null"/> when nobody owns it — an old keyboard, a payload from a
    /// version that no longer exists, or something a client made up. The caller answers those with a toast rather
    /// than with silence, because a button that does nothing at all reads as a broken bot.
    /// </summary>
    public bool TryRoute(IncomingUpdate update, out ICallbackHandler? handler, out CallbackData? data)
    {
        ArgumentNullException.ThrowIfNull(update);

        handler = null;
        data = null;
        if (update.Callback is not { } callback || !CallbackData.TryParse(callback.Data, out CallbackData? parsed))
        {
            return false;
        }

        handler = Find(parsed.Prefix);
        data = parsed;
        return handler is not null;
    }
}
