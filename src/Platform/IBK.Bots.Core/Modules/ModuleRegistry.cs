using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Telegram;

namespace IBK.Bots.Core.Modules;

/// <summary>
/// Every registered module and everything the container collected from them, checked once while the host is composed
/// (plan/09 §5). The checks are all of the same kind and all for the same reason: two modules claiming one piece of
/// ground — a code, a two-letter callback prefix, a flow code, an event code, an operation, an approval kind — is a
/// bug whose symptom is data written in the wrong module, noticed months later by an accountant. A process that
/// refuses to start is a far cheaper way to find out, and every message names both claimants so the fix is obvious.
/// <para>
/// It also checks the other direction: a flow, a button or an operation that arrived in the container saying it
/// belongs to a module nobody registered is orphaned, and an orphan would be invisible to the menu, to the limits and
/// to the logs while still answering people.
/// </para>
/// </summary>
public sealed class ModuleRegistry
{
    private readonly Dictionary<string, IBotModule> _modules = new(StringComparer.Ordinal);

    public ModuleRegistry(
        IEnumerable<IBotModule> modules,
        IEnumerable<IFlow> flows,
        IEnumerable<IModuleOperation> operations,
        IEnumerable<IApprovalHandler> approvals,
        IEnumerable<IReminderKind> reminders)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(flows);
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(approvals);
        ArgumentNullException.ThrowIfNull(reminders);

        Dictionary<string, string> prefixes = new(StringComparer.Ordinal);
        Dictionary<string, string> events = new(StringComparer.Ordinal);

        foreach (IBotModule module in modules)
        {
            Check(module);

            if (!_modules.TryAdd(module.Code, module))
            {
                throw new InvalidOperationException(
                    $"Two modules are registered as \"{module.Code}\": {Name(_modules[module.Code])} and {Name(module)}.");
            }

            Claim(prefixes, module.CallbackPrefix, Name(module), "callback prefix");
            foreach (EventDefinition definition in module.Events)
            {
                if (definition.ModuleCode != module.Code)
                {
                    throw new InvalidOperationException(
                        $"{Name(module)} declares the event \"{definition.Code}\", which says it belongs to module \"{definition.ModuleCode}\".");
                }

                Claim(events, definition.Code, Name(module), "event code");
            }
        }

        Flows = [.. Owned(flows, static flow => flow.ModuleCode, static flow => flow.Code, "flow")];
        Operations = [.. Owned(operations, static operation => operation.ModuleCode, static operation => operation.Code, "operation")];
        Approvals = [.. Owned(approvals, static handler => handler.ModuleCode, static handler => handler.Kind, "approval kind")];
        Reminders = [.. Owned(reminders, static kind => kind.ModuleCode, static kind => kind.Code, "reminder kind")];
        CheckEntryFlows();
    }

    /// <summary>The modules, in registration order — which is the order the composition root lists them in.</summary>
    public IReadOnlyList<IBotModule> All => [.. _modules.Values];

    /// <summary>Every flow the registered modules contributed.</summary>
    public IReadOnlyList<IFlow> Flows { get; }

    public IReadOnlyList<IModuleOperation> Operations { get; }

    public IReadOnlyList<IApprovalHandler> Approvals { get; }

    public IReadOnlyList<IReminderKind> Reminders { get; }

    public IBotModule? Find(string? code) => code is null ? null : _modules.GetValueOrDefault(code);

    /// <summary>The flow a module's main-menu button starts.</summary>
    public IFlow? EntryFlow(string moduleCode) =>
        Find(moduleCode) is { } module ? Flows.FirstOrDefault(flow => flow.Code == module.MenuEntry.EntryFlowCode) : null;

    /// <summary>What one module says about itself — every check that can be made without looking at the others.</summary>
    private static void Check(IBotModule module)
    {
        ArgumentNullException.ThrowIfNull(module);

        if (!ModuleCodes.IsKnown(module.Code) || module.Code == ModuleCodes.Core)
        {
            throw new InvalidOperationException(
                $"{Name(module)} calls itself \"{module.Code}\", which is not one of the module codes of this platform ({string.Join(", ", ModuleCodes.Visible)}).");
        }

        if (!CallbackPrefixes.IsKnown(module.CallbackPrefix) || CallbackPrefixes.ModuleOf(module.CallbackPrefix) != module.Code)
        {
            throw new InvalidOperationException(
                $"{Name(module)} claims the callback prefix \"{module.CallbackPrefix}\", which UI_KIT §3 does not give to \"{module.Code}\".");
        }
    }

    /// <summary>
    /// The things the container collected, each checked against the module it names: that the module exists, and that
    /// no two of them claim the same code.
    /// </summary>
    private IEnumerable<T> Owned<T>(IEnumerable<T> contributed, Func<T, string> moduleOf, Func<T, string> codeOf, string kind)
    {
        Dictionary<string, string> taken = new(StringComparer.Ordinal);
        foreach (T item in contributed)
        {
            string module = moduleOf(item);

            // Core contributes flows of its own — the question "why?" of part 25 is one. They are the platform's,
            // not a module's, so they claim their code against collisions and are then left out of what the
            // registry reports as "what the modules brought", which is what every caller of it means.
            if (module == ModuleCodes.Core)
            {
                Claim(taken, codeOf(item), module, kind);
                continue;
            }

            if (!_modules.ContainsKey(module))
            {
                throw new InvalidOperationException(
                    $"The {kind} \"{codeOf(item)}\" says it belongs to module \"{module}\", which is not registered in this process.");
            }

            Claim(taken, codeOf(item), module, kind);
            yield return item;
        }
    }

    /// <summary>
    /// A module's buttons must carry its own two letters; Core's own prefixes are not a module's to take. It is
    /// checked after the container is built rather than while the registry is constructed, because the handlers are
    /// where the conversation engine lives and the engine needs the menu, which needs this registry.
    /// </summary>
    public void CheckCallbacks(IEnumerable<ICallbackHandler> callbacks)
    {
        ArgumentNullException.ThrowIfNull(callbacks);

        foreach (ICallbackHandler handler in callbacks.Where(handler => !CallbackPrefixes.CoreOwned.Contains(handler.Prefix, StringComparer.Ordinal)))
        {
            string module = CallbackPrefixes.ModuleOf(handler.Prefix);
            if (!_modules.ContainsKey(module))
            {
                throw new InvalidOperationException(
                    $"{handler.GetType().Name} handles the callback prefix \"{handler.Prefix}\", which belongs to module \"{module}\" — not registered in this process.");
            }
        }
    }

    /// <summary>A menu button that starts nothing is the one bug a person would report as "кнопка не працює".</summary>
    private void CheckEntryFlows()
    {
        foreach (IBotModule module in _modules.Values.Where(module => EntryFlow(module.Code) is null))
        {
            throw new InvalidOperationException(
                $"{Name(module)} says its menu button starts the flow \"{module.MenuEntry.EntryFlowCode}\", which it did not register.");
        }
    }

    private static void Claim(Dictionary<string, string> taken, string what, string claimant, string kind)
    {
        if (!taken.TryAdd(what, claimant))
        {
            throw new InvalidOperationException(
                $"The {kind} \"{what}\" is claimed by {taken[what]} and by {claimant}; it belongs to one of them.");
        }
    }

    private static string Name(IBotModule module) => module.GetType().Name;
}
