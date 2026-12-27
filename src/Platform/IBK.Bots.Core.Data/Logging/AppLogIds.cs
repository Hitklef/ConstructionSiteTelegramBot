using IBK.Bots.Core.Data.Migrations;
using Npgsql;

namespace IBK.Bots.Core.Data.Logging;

/// <summary>
/// Hands out <c>core.app_log</c> ids without a round trip per event (plan/06 §4): one <c>nextval</c> reserves a block of
/// <see cref="AppLogSchema.IdBlockSize"/>, and the process gives them out from memory. The incident code the user sees
/// is this id in base32, so it must be known before the row is written, not after.
/// A restart abandons the rest of the block; an id is an identifier, not a count.
/// </summary>
public sealed class AppLogIds(IDatabaseConnections connections) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _next;
    private long _blockEnd;

    /// <summary>The next id; takes a new block when the current one is spent.</summary>
    public async ValueTask<long> NextAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_next > _blockEnd)
            {
                await TakeBlockAsync(cancellationToken);
            }

            return _next++;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>A whole run of ids at once, for a batch that is written together.</summary>
    public async ValueTask<long[]> NextAsync(int count, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);

        long[] ids = new long[count];
        for (int i = 0; i < count; i++)
        {
            ids[i] = await NextAsync(cancellationToken);
        }

        return ids;
    }

    public void Dispose() => _gate.Dispose();

    private async Task TakeBlockAsync(CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = connections.Runtime.CreateCommand(
            $"SELECT nextval('{CoreDbContext.SchemaName}.{AppLogSchema.IdSequence}')");
        long high = (long)(await command.ExecuteScalarAsync(cancellationToken))!;
        _blockEnd = high;
        _next = high - AppLogSchema.IdBlockSize + 1;
    }
}
