using IBK.Bots.Core.Abstractions.Modules;

namespace IBK.Bots.Core.Approvals;

/// <summary>
/// Which module answers for which kind of approval (plan/25 §4). A kind stored in a row months ago is text; this is
/// what turns it back into the code that knows how to draw the card and what a ✅ actually changes.
/// <para>
/// A kind with no handler in this binary is not a crash: it is a module that was switched off, or a row from a
/// version that had it. Core refuses the decision with a sentence naming the kind rather than throwing, because the
/// person pressing the button did nothing wrong and the row is still there when the module comes back.
/// </para>
/// </summary>
public sealed class ApprovalHandlerRegistry
{
    private readonly Dictionary<string, IApprovalHandler> _handlers;

    /// <summary>
    /// The handlers come straight from the container rather than through <c>ModuleRegistry</c>. They would be the
    /// same objects either way, but this registry is reached from the conversation engine — Core's own reason flow
    /// needs it — so going through the module registry would be a cycle the container is right to refuse. Ownership
    /// is still checked once, by <c>ModuleRegistry</c>, where every other contribution is checked.
    /// </summary>
    public ApprovalHandlerRegistry(IEnumerable<IApprovalHandler> handlers)
    {
        ArgumentNullException.ThrowIfNull(handlers);
        _handlers = handlers.ToDictionary(static handler => handler.Kind, StringComparer.Ordinal);
    }

    /// <summary>Every kind this binary can decide; what an office queue screen may filter by.</summary>
    public IReadOnlyList<IApprovalHandler> All => [.. _handlers.Values];

    public IApprovalHandler? Find(string? kind) => kind is null ? null : _handlers.GetValueOrDefault(kind);

    public bool IsKnown(string? kind) => Find(kind) is not null;
}
