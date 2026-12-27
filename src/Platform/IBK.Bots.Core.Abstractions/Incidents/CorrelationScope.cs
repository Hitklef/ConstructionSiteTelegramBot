namespace IBK.Bots.Core.Abstractions.Incidents;

/// <summary>
/// The id of the update currently being handled (plan/06 §4). It is generated once per update (part 07), flows with
/// the asynchronous work of that update, and is written into every log record, job, notification and approval created
/// along the way — so that one failure can be told from a thousand identical-looking ones.
/// </summary>
public static class CorrelationScope
{
    private static readonly AsyncLocal<Guid?> Current = new();

    /// <summary>The id of the update being handled here, or <see langword="null"/> outside one (a job, the start sequence).</summary>
    public static Guid? Id => Current.Value;

    /// <summary>A fresh id: version 7, so the log sorts by time even when the id is all we have.</summary>
    public static Guid New() => Guid.CreateVersion7();

    /// <summary>Runs the rest of this logical call under the given id; disposing restores what was there before.</summary>
    public static IDisposable Begin(Guid correlationId)
    {
        Guid? previous = Current.Value;
        Current.Value = correlationId;
        return new Restore(previous);
    }

    private sealed class Restore(Guid? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (!_disposed)
            {
                Current.Value = previous;
                _disposed = true;
            }
        }
    }
}
