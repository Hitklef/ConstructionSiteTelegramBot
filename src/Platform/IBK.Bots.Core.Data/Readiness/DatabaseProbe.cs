using System.Diagnostics;
using IBK.Bots.Core.Abstractions;
using Npgsql;

namespace IBK.Bots.Core.Data.Readiness;

/// <summary>
/// Readiness condition "the database answers" (plan/04 §5: DB ping ≤ 1 s ago): <c>SELECT 1</c> on the application pool with a
/// one-second budget, its outcome cached for one second so that a busy <c>/readyz</c> never floods PostgreSQL, and concurrent
/// callers share one in-flight ping.
/// </summary>
public sealed class DatabaseProbe(IDatabaseConnections connections) : IReadinessProbe
{
    public static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(1);

    public static readonly TimeSpan Budget = TimeSpan.FromSeconds(1);

    private readonly Lock _gate = new();
    private Task<string?>? _inflight;
    private string? _lastResult;
    private long _lastAt = long.MinValue;

    public string Name => "database";

    public ValueTask<string?> CheckAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_lastAt != long.MinValue && Stopwatch.GetElapsedTime(_lastAt) < CacheFor)
            {
                return ValueTask.FromResult(_lastResult);
            }

            _inflight ??= PingAsync();
            return new ValueTask<string?>(_inflight.WaitAsync(cancellationToken));
        }
    }

    private async Task<string?> PingAsync()
    {
        string? result;
        try
        {
            using CancellationTokenSource budget = new(Budget);
            await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(budget.Token);
            await using NpgsqlCommand command = new("SELECT 1", connection);
            await command.ExecuteScalarAsync(budget.Token);
            result = null;
        }
        catch (OperationCanceledException)
        {
            result = $"database did not answer within {Budget.TotalSeconds:F0} s";
        }
        catch (Exception exception) when (exception is NpgsqlException or System.Net.Sockets.SocketException or TimeoutException or InvalidOperationException)
        {
            result = $"database unreachable: {exception.Message}";
        }

        lock (_gate)
        {
            _lastResult = result;
            _lastAt = Stopwatch.GetTimestamp();
            _inflight = null;
        }

        return result;
    }
}
