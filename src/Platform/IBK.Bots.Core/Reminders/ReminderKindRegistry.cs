using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Modules;

namespace IBK.Bots.Core.Reminders;

/// <summary>
/// The reminder kinds the running binary knows (plan/10 §4). A rule stores a kind as text, so this is what turns a
/// row somebody wrote months ago into the code that decides whether anything is actually missing today.
/// <para>
/// A kind that is not here is not an error: it is a module that was switched off, or a rule from a version that had
/// it. The evaluator skips such a rule quietly rather than failing every minute — which is why this returns
/// <see langword="null"/> instead of throwing.
/// </para>
/// </summary>
public sealed class ReminderKindRegistry
{
    private readonly Lazy<Dictionary<string, IReminderKind>> _kinds;

    /// <summary>
    /// The registry of modules is taken lazily, and the kinds are read on first use rather than here. A module that
    /// puts a reminder screen in front of somebody depends on the rules, the rules on this, and this on the module
    /// registry — which is built from the flows that module registers. Microsoft's container does not merely refuse
    /// such a cycle at startup, it hangs on one, so the platform breaks every such loop with <see cref="Lazy{T}"/>
    /// (ARCHITECTURE §3). By the time anything asks for a kind, every module has long been registered.
    /// </summary>
    public ReminderKindRegistry(Lazy<ModuleRegistry> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        _kinds = new Lazy<Dictionary<string, IReminderKind>>(
            () => modules.Value.Reminders.ToDictionary(static kind => kind.Code, StringComparer.Ordinal));
    }

    /// <summary>Every kind an admin may choose from when writing a rule (part 18).</summary>
    public IReadOnlyList<IReminderKind> All => [.. _kinds.Value.Values];

    public IReminderKind? Find(string? code) => code is null ? null : _kinds.Value.GetValueOrDefault(code);

    /// <summary>Whether a rule may be written for this kind at all — what <c>IReminderRules.CreateAsync</c> asks.</summary>
    public bool IsKnown(string? code) => Find(code) is not null;
}
