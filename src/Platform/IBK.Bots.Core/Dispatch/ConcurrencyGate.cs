namespace IBK.Bots.Core.Dispatch;

/// <summary>
/// A semaphore whose size is read at every admission (plan/07 §4). <see cref="SemaphoreSlim"/> cannot do that: its
/// count is fixed when it is built, so a limit that lives in the settings tier — where an admin may change it without
/// a restart — needs a gate that asks the setting each time it decides. That is the whole of this class; it is the
/// one primitive behind the handler limits, the per-module limits and the heavy-operation gate.
/// A limit that is raised takes effect as slots come free rather than instantly, which is the right trade: nobody is
/// ever admitted over the current limit, and nobody waits longer than one running operation.
/// </summary>
internal sealed class ConcurrencyGate(Func<int> limit)
{
    private readonly Lock _gate = new();
    private readonly Queue<TaskCompletionSource> _waiting = new();
    private int _inUse;

    /// <summary>How many slots are taken right now.</summary>
    public int InUse
    {
        get
        {
            lock (_gate)
            {
                return _inUse;
            }
        }
    }

    /// <summary>How many callers are waiting for one.</summary>
    public int Waiting
    {
        get
        {
            lock (_gate)
            {
                return _waiting.Count;
            }
        }
    }

    /// <summary>Takes a slot, waiting for one if they are all taken. Dispose the result to give it back.</summary>
    public ValueTask<IDisposable> EnterAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled<IDisposable>(cancellationToken);
        }

        TaskCompletionSource waiter;
        lock (_gate)
        {
            if (_inUse < Limit)
            {
                _inUse++;
                return ValueTask.FromResult<IDisposable>(new Slot(this));
            }

            waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiting.Enqueue(waiter);
        }

        return new ValueTask<IDisposable>(WaitAsync(waiter, cancellationToken));
    }

    private int Limit => Math.Max(1, limit());

    private async Task<IDisposable> WaitAsync(TaskCompletionSource waiter, CancellationToken cancellationToken)
    {
        // A cancelled waiter stays in the queue but can no longer be completed, so the next release simply skips it;
        // that is why releasing hands the slot to the first waiter that accepts it rather than to the first in line.
        await using CancellationTokenRegistration registration = cancellationToken.Register(
            static state => ((TaskCompletionSource)state!).TrySetCanceled(), waiter);
        await waiter.Task;
        return new Slot(this);
    }

    private void Release()
    {
        lock (_gate)
        {
            _inUse--;
            while (_inUse < Limit && _waiting.Count > 0)
            {
                if (_waiting.Dequeue().TrySetResult())
                {
                    _inUse++;
                }
            }
        }
    }

    private sealed class Slot(ConcurrencyGate gate) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                gate.Release();
            }
        }
    }
}
