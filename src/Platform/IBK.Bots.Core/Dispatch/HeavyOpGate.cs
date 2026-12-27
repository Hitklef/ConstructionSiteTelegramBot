using System.Collections.Concurrent;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;

namespace IBK.Bots.Core.Dispatch;

/// <summary>
/// The door in front of vision, AI, uploads and renders (SECURITY §4). It refuses and it queues, and the difference
/// is the point: a person who already has <c>flood.pending_heavy_per_user</c> photos in flight is told so at once,
/// because making them wait in a queue they cannot see is worse than an honest "wait for the previous one"; a module
/// that is at <c>module.max_heavy_ops</c> simply makes the next caller wait, because that is a resource limit and not
/// the person's fault. The platform's own jobs (<see cref="HeavyOpCallers.Platform"/>) only ever meet the second rule.
/// </summary>
public sealed class HeavyOpGate(ISettings settings) : IHeavyOpGate
{
    public const string ModuleKey = "module.max_heavy_ops";

    public const string PerUserKey = "flood.pending_heavy_per_user";

    private readonly ConcurrentDictionary<string, ConcurrencyGate> _modules = new(StringComparer.Ordinal);
    private readonly Dictionary<long, int> _perUser = [];
    private readonly Lock _gate = new();
    private int _inFlight;

    public int InFlight => Volatile.Read(ref _inFlight);

    public async Task<IDisposable?> TryAcquireAsync(string moduleCode, long telegramUserId, CancellationToken cancellationToken = default)
    {
        if (!TryReserveForUser(telegramUserId))
        {
            return null;
        }

        try
        {
            ConcurrencyGate gate = _modules.GetOrAdd(
                ModuleCodes.IsKnown(moduleCode) ? moduleCode : ModuleCodes.Core,
                _ => new ConcurrencyGate(() => settings.Resolve<int>(ModuleKey)));
            IDisposable slot = await gate.EnterAsync(cancellationToken);
            Interlocked.Increment(ref _inFlight);
            return new Lease(this, telegramUserId, slot);
        }
        catch
        {
            ReleaseForUser(telegramUserId);
            throw;
        }
    }

    /// <summary>How many heavy operations this person has in flight — what the refusal message is about.</summary>
    public int InFlightFor(long telegramUserId)
    {
        lock (_gate)
        {
            return _perUser.GetValueOrDefault(telegramUserId);
        }
    }

    private bool TryReserveForUser(long telegramUserId)
    {
        if (telegramUserId == HeavyOpCallers.Platform)
        {
            return true;
        }

        int limit = Math.Max(1, settings.Resolve<int>(PerUserKey));
        lock (_gate)
        {
            int pending = _perUser.GetValueOrDefault(telegramUserId);
            if (pending >= limit)
            {
                return false;
            }

            _perUser[telegramUserId] = pending + 1;
            return true;
        }
    }

    private void ReleaseForUser(long telegramUserId)
    {
        if (telegramUserId == HeavyOpCallers.Platform)
        {
            return;
        }

        lock (_gate)
        {
            int pending = _perUser.GetValueOrDefault(telegramUserId);
            if (pending <= 1)
            {
                _perUser.Remove(telegramUserId);
            }
            else
            {
                _perUser[telegramUserId] = pending - 1;
            }
        }
    }

    private sealed class Lease(HeavyOpGate gate, long telegramUserId, IDisposable slot) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0)
            {
                return;
            }

            slot.Dispose();
            gate.ReleaseForUser(telegramUserId);
            Interlocked.Decrement(ref gate._inFlight);
        }
    }
}
