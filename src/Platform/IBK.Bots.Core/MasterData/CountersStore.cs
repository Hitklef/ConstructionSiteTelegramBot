using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data;
using Npgsql;

namespace IBK.Bots.Core.MasterData;

/// <summary>
/// The service-side sequences (DB_SCHEMA §1.2 <c>core.counters</c>). One statement per number — insert or increment and
/// return in the same round trip — so two processes handing out delivery numbers at the same moment never collide.
/// Parameterised, never string-built (SECURITY §2).
/// </summary>
public sealed class CountersStore(IDatabaseConnections connections) : ICounters
{
    public async Task<long> NextAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(
            $"""
            INSERT INTO {CoreDbContext.SchemaName}.counters (key, value) VALUES ($1, 1)
            ON CONFLICT (key) DO UPDATE SET value = {CoreDbContext.SchemaName}.counters.value + 1
            RETURNING value
            """,
            connection);
        command.Parameters.AddWithValue(key);
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    public async Task<long> PeekAsync(string key, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new($"SELECT value FROM {CoreDbContext.SchemaName}.counters WHERE key = $1", connection);
        command.Parameters.AddWithValue(key);
        return await command.ExecuteScalarAsync(cancellationToken) is long value ? value : 0;
    }
}
