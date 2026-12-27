using IBK.Bots.Core.Abstractions;

namespace IBK.Bots.Core.Data.Startup;

/// <summary>
/// Readiness condition "migrations completed" (ARCHITECTURE §11): <c>/readyz</c> stays 503 until the migrator has run once —
/// also while a component that owns the readiness signal (the legacy polling) has already opened the gate.
/// Keeps the last run so that <c>--check-startup</c> can report what was applied.
/// </summary>
public sealed class MigrationState : IReadinessProbe
{
    private readonly TaskCompletionSource _completed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private volatile MigrationRunResult? _lastRun;

    public string Name => "migrations";

    public bool Completed => _lastRun is not null;

    /// <summary>The most recent run, or <see langword="null"/> while the migrator has not finished.</summary>
    public MigrationRunResult? LastRun => _lastRun;

    public void MarkCompleted(MigrationRunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        _lastRun = result;
        _completed.TrySetResult();
    }

    /// <summary>
    /// Waits until the migrations are done. Hosted services start with Kestrel, before the migrations run
    /// (ARCHITECTURE §2), so anything that reads a table — the master-data cache, the workers of later parts —
    /// awaits this first instead of failing on a schema that does not exist yet.
    /// </summary>
    public Task WaitForCompletionAsync(CancellationToken cancellationToken) => _completed.Task.WaitAsync(cancellationToken);

    public ValueTask<string?> CheckAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(_lastRun is null ? "database migrations have not completed" : null);
}
