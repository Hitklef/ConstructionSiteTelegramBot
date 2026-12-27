using Npgsql;
using NpgsqlTypes;

namespace IBK.Bots.Core.Data.Files;

/// <summary>
/// <c>core.objects.state</c> (DB_SCHEMA §1.1): the per-module technical facts about an object that are not master
/// data — today the Drive folder ids of plan/12. One JSON object per module under the module's code, one key per
/// fact, written with a JSON merge so that two modules never overwrite each other's part.
/// </summary>
public sealed class ObjectStateStore(IDatabaseConnections connections)
{
    private const string Table = CoreDbContext.SchemaName + ".objects";

    private static readonly string GetSql = $"SELECT state -> @module ->> @key FROM {Table} WHERE id = @id";

    private static readonly string SetSql = $$"""
        UPDATE {{Table}}
        SET state = COALESCE(state, '{}'::jsonb)
            || jsonb_build_object(@module, COALESCE(state -> @module, '{}'::jsonb) || jsonb_build_object(@key, @value))
        WHERE id = @id
        """;

    public async Task<string?> GetAsync(long objectId, string moduleCode, string key, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(GetSql, connection);
        command.Parameters.AddWithValue("id", objectId);
        command.Parameters.AddWithValue("module", moduleCode);
        command.Parameters.AddWithValue("key", key);
        object? value = await command.ExecuteScalarAsync(cancellationToken);
        return value is string text ? text : null;
    }

    public async Task SetAsync(long objectId, string moduleCode, string key, string value, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(SetSql, connection);
        command.Parameters.AddWithValue("id", objectId);
        command.Parameters.AddWithValue("module", NpgsqlDbType.Text, moduleCode);
        command.Parameters.AddWithValue("key", NpgsqlDbType.Text, key);
        command.Parameters.AddWithValue("value", NpgsqlDbType.Text, value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
