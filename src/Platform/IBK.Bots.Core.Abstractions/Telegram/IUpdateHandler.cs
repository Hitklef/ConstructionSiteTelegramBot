namespace IBK.Bots.Core.Abstractions.Telegram;

/// <summary>What an update handler gets unless it says otherwise.</summary>
public static class UpdateHandlerDefaults
{
    /// <summary>
    /// How long an interactive handler may take (SECURITY §4). It is a budget, not a guess: past it the person is
    /// waiting for something that is not coming, so the handler is cancelled and told to try again. Work that
    /// legitimately takes longer belongs behind <see cref="IHeavyOpGate"/> and a job, not in a handler.
    /// </summary>
    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(10);
}

/// <summary>
/// What the dispatcher hands a delivered update to (plan/07 §5). The conversation engine of part 08 is the one
/// implementation. The dispatcher has already
/// guaranteed everything a handler would otherwise have to worry about: the update is not a duplicate, no other
/// update of the same chat is running, the correlation id is in scope, the limits were honoured and an exception
/// thrown from here becomes an incident and an error screen instead of a lost update.
/// </summary>
public interface IUpdateHandler
{
    /// <summary>
    /// Whose limits this update counts against (plan/07 §4): the module of the draft being filled, or the module of
    /// the callback prefix, or <see cref="ModuleCodes.Core"/> for main-menu traffic. The handler decides, because
    /// only it knows what the person is in the middle of.
    /// </summary>
    string ModuleFor(IncomingUpdate update) =>
        update is null ? ModuleCodes.Core : CallbackPrefixes.ModuleOf(CallbackData.PrefixOf(update.Callback?.Data));

    /// <summary>
    /// Whether photos sent as one album should arrive as a single update. A handler that says no sees each photo
    /// separately; the engine says yes, and the dispatcher's tests say no to watch the photos one by one.
    /// </summary>
    bool CollectsMediaGroups => true;

    /// <summary>
    /// How long this handler may take before the dispatcher cancels it. The default is the interactive budget; the
    /// dispatcher's tests shorten it to prove the kill, and nothing in the platform lengthens it — long work belongs
    /// in a job behind <see cref="IHeavyOpGate"/>.
    /// </summary>
    TimeSpan Budget => UpdateHandlerDefaults.Budget;

    /// <summary>Handles one update. The token carries <see cref="Budget"/>.</summary>
    Task HandleAsync(IncomingUpdate update, CancellationToken cancellationToken);
}

/// <summary>
/// A handler of one callback prefix (UI_KIT §3). Core registers its own (<c>co</c>, <c>ap</c>, <c>rm</c>, <c>rp</c>)
/// and a module registers the one it declares; two handlers claiming the same prefix stop the process at startup,
/// because a button that could go to two places is worse than a bot that will not start.
/// </summary>
public interface ICallbackHandler
{
    /// <summary>The two letters this handler owns.</summary>
    string Prefix { get; }

    /// <summary>
    /// Acts on a press and returns the toast to show, or <see langword="null"/> for a silent acknowledgement — the
    /// dispatcher answers Telegram, so a handler can never forget to and the one-second rule holds by construction.
    /// The data has been parsed and its shape checked, but nothing else: the handler still has to authorise the
    /// caller against the subject before acting (SECURITY §4), because anyone can forge a payload.
    /// </summary>
    Task<string?> HandleAsync(CallbackData data, IncomingUpdate update, CancellationToken cancellationToken);
}
