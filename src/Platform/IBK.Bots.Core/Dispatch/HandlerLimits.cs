using System.Collections.Concurrent;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;

namespace IBK.Bots.Core.Dispatch;

/// <summary>
/// How many updates may be handled at once, in total and per module (plan/07 §4, SECURITY §4). The order matters and
/// is deliberate: a handler takes its <b>module's</b> slot first and the shared one second. The other way round, a
/// module that is slow or flooded would sit on shared slots while waiting for its own, and one module's bad day would
/// become every module's bad day.
/// </summary>
public sealed class HandlerLimits(ISettings settings)
{
    public const string TotalKey = "dispatcher.max_handlers_total";

    public const string ModuleKey = "module.max_handlers";

    private readonly ConcurrentDictionary<string, ConcurrencyGate> _modules = new(StringComparer.Ordinal);
    private readonly ConcurrencyGate _total = new(() => settings.Resolve<int>(TotalKey));

    /// <summary>How many handlers are running; <c>/metrics</c> and the digest read it.</summary>
    public int InFlight => _total.InUse;

    /// <summary>How many updates are waiting for a slot.</summary>
    public int Waiting => _total.Waiting;

    /// <summary>Waits for room for one more handler of this module. Dispose to give both slots back.</summary>
    public async Task<IDisposable> EnterAsync(string module, CancellationToken cancellationToken)
    {
        ConcurrencyGate gate = _modules.GetOrAdd(
            ModuleCodes.IsKnown(module) ? module : ModuleCodes.Core,
            _ => new ConcurrencyGate(() => settings.Resolve<int>(ModuleKey)));

        IDisposable moduleSlot = await gate.EnterAsync(cancellationToken);
        try
        {
            IDisposable totalSlot = await _total.EnterAsync(cancellationToken);
            return new Pair(moduleSlot, totalSlot);
        }
        catch
        {
            moduleSlot.Dispose();
            throw;
        }
    }

    /// <summary>How many handlers of one module are running.</summary>
    public int InFlightFor(string module) =>
        _modules.TryGetValue(module, out ConcurrencyGate? gate) ? gate.InUse : 0;

    private sealed class Pair(IDisposable first, IDisposable second) : IDisposable
    {
        public void Dispose()
        {
            second.Dispose();
            first.Dispose();
        }
    }
}
