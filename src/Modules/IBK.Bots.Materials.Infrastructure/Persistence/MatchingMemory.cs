using System.Text.Json;
using IBK.Bots.Core.Data;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using Npgsql;
using NpgsqlTypes;

namespace IBK.Bots.Materials.Infrastructure.Persistence;

/// <summary>
/// <c>materials.match_dictionary</c>, <c>substitutions</c> and <c>questions</c> (DB_SCHEMA §4) — what this bot has
/// learned about how suppliers write things. It is the difference between a module that asks the same question
/// every month and one that asks it once.
/// </summary>
internal sealed class MatchingMemory(IDatabaseConnections connections) : IMatchingMemory
{
    private const string Dictionary = "materials.match_dictionary";

    private const string Substitutions = "materials.substitutions";

    private const string Questions = "materials.questions";

    private const string DictionaryColumns =
        "id, doc_text_normalized, supplier_normalized, object_id, resource_item_pos_no, target_name, source";

    private const string SubstitutionColumns = """
        id, object_id, supplier_normalized, ordered_resource_item_id, ordered_name_normalized,
        delivered_name_normalized, confirmed_by_foreman, confirmed_by_office, times_used
        """;

    /// <summary>This object's entries first, then the ones that apply everywhere.</summary>
    private static readonly string DictionarySql = $"""
        SELECT {DictionaryColumns} FROM {Dictionary}
        WHERE object_id IS NULL OR object_id = @object_id
        ORDER BY object_id NULLS LAST, supplier_normalized NULLS LAST, id
        """;

    private static readonly string RememberSql = $"""
        INSERT INTO {Dictionary} (doc_text_normalized, supplier_normalized, object_id, resource_item_pos_no, target_name, source, created_at)
        VALUES (@text, @supplier, @object_id, @pos_no, @target, @source, now())
        ON CONFLICT (doc_text_normalized, supplier_normalized, object_id)
        DO UPDATE SET resource_item_pos_no = excluded.resource_item_pos_no, target_name = excluded.target_name, source = excluded.source
        RETURNING {DictionaryColumns}
        """;

    private static readonly string SubstitutionsSql = $"""
        SELECT {SubstitutionColumns} FROM {Substitutions}
        WHERE object_id IS NULL OR object_id = @object_id
        ORDER BY object_id NULLS LAST, id
        """;

    private static readonly string RecordSubstitutionSql = $"""
        INSERT INTO {Substitutions}
            (object_id, supplier_normalized, ordered_resource_item_id, ordered_name_normalized, delivered_name_normalized,
             confirmed_by_foreman, confirmed_by_office, confirmed_at, times_used, created_at)
        VALUES (@object_id, @supplier, @resource_item_id, @ordered, @delivered, @foreman, @office, @confirmed_at, 0, @at)
        ON CONFLICT (ordered_name_normalized, delivered_name_normalized, supplier_normalized, object_id)
        DO UPDATE SET
            confirmed_by_foreman = coalesce({Substitutions}.confirmed_by_foreman, excluded.confirmed_by_foreman),
            confirmed_by_office = coalesce({Substitutions}.confirmed_by_office, excluded.confirmed_by_office),
            confirmed_at = coalesce({Substitutions}.confirmed_at, excluded.confirmed_at)
        RETURNING {SubstitutionColumns}
        """;

    private static readonly string UsedSql = $"UPDATE {Substitutions} SET times_used = times_used + 1 WHERE id = @id";

    private static readonly string AskSql = $"""
        INSERT INTO {Questions} (delivery_item_id, object_id, kind, question, options, status, asked_at)
        VALUES (@item_id, @object_id, @kind, @question, @options, 'open', @at)
        RETURNING id
        """;

    private static readonly string ResolveSql = $"""
        UPDATE {Questions} SET status = 'resolved', answer = @answer, resolved_by = @actor, resolved_at = @at
        WHERE delivery_item_id = @item_id AND status = 'open'
        """;

    public async Task<IReadOnlyList<DictionaryEntry>> DictionaryAsync(long objectId, CancellationToken cancellationToken = default)
    {
        List<DictionaryEntry> entries = [];
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(DictionarySql, connection);
        command.Parameters.AddWithValue("object_id", objectId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            entries.Add(ReadEntry(reader));
        }

        return entries;
    }

    public async Task<DictionaryEntry> RememberAsync(
        string docTextNormalized,
        string? supplierNormalized,
        long? objectId,
        string resourceItemPosNo,
        string targetName,
        string source,
        CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(RememberSql, connection);
        command.Parameters.AddWithValue("text", docTextNormalized);
        command.Parameters.AddWithValue("supplier", (object?)supplierNormalized ?? DBNull.Value);
        command.Parameters.AddWithValue("object_id", (object?)objectId ?? DBNull.Value);
        command.Parameters.AddWithValue("pos_no", resourceItemPosNo);
        command.Parameters.AddWithValue("target", targetName);
        command.Parameters.AddWithValue("source", source);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return ReadEntry(reader);
    }

    public async Task<IReadOnlyList<Substitution>> SubstitutionsAsync(long objectId, CancellationToken cancellationToken = default)
    {
        List<Substitution> found = [];
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(SubstitutionsSql, connection);
        command.Parameters.AddWithValue("object_id", objectId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            found.Add(ReadSubstitution(reader));
        }

        return found;
    }

    public async Task<Substitution> RecordSubstitutionAsync(
        long? objectId,
        string? supplierNormalized,
        long? orderedResourceItemId,
        string orderedNameNormalized,
        string deliveredNameNormalized,
        long? confirmedByForeman,
        long? confirmedByOffice,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(RecordSubstitutionSql, connection);
        command.Parameters.AddWithValue("object_id", (object?)objectId ?? DBNull.Value);
        command.Parameters.AddWithValue("supplier", (object?)supplierNormalized ?? DBNull.Value);
        command.Parameters.AddWithValue("resource_item_id", (object?)orderedResourceItemId ?? DBNull.Value);
        command.Parameters.AddWithValue("ordered", orderedNameNormalized);
        command.Parameters.AddWithValue("delivered", deliveredNameNormalized);
        command.Parameters.AddWithValue("foreman", (object?)confirmedByForeman ?? DBNull.Value);
        command.Parameters.AddWithValue("office", (object?)confirmedByOffice ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "confirmed_at",
            NpgsqlDbType.TimestampTz,
            confirmedByForeman is not null && confirmedByOffice is not null ? at : (object)DBNull.Value);
        command.Parameters.AddWithValue("at", NpgsqlDbType.TimestampTz, at);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return ReadSubstitution(reader);
    }

    public async Task UsedAsync(long substitutionId, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(UsedSql, connection);
        command.Parameters.AddWithValue("id", substitutionId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<long> AskAsync(
        long deliveryItemId,
        long objectId,
        string kind,
        string question,
        IReadOnlyList<MatchCandidate> options,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(AskSql, connection);
        command.Parameters.AddWithValue("item_id", deliveryItemId);
        command.Parameters.AddWithValue("object_id", objectId);
        command.Parameters.AddWithValue("kind", kind);
        command.Parameters.AddWithValue("question", question.Length > 500 ? question[..500] : question);
        command.Parameters.AddWithValue(
            "options",
            NpgsqlDbType.Jsonb,
            JsonSerializer.Serialize(options.Select(static option => new { option.Key, option.Name, option.Unit, option.Score })));
        command.Parameters.AddWithValue("at", NpgsqlDbType.TimestampTz, at);
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    public async Task ResolveAsync(
        long deliveryItemId,
        string answer,
        long actorUserId,
        DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(ResolveSql, connection);
        command.Parameters.AddWithValue("item_id", deliveryItemId);
        command.Parameters.AddWithValue("answer", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(new { answer }));
        command.Parameters.AddWithValue("actor", actorUserId);
        command.Parameters.AddWithValue("at", NpgsqlDbType.TimestampTz, at);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static DictionaryEntry ReadEntry(NpgsqlDataReader reader) =>
        new(
            reader.GetInt64(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetInt64(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6));

    private static Substitution ReadSubstitution(NpgsqlDataReader reader) =>
        new(
            reader.GetInt64(0),
            reader.IsDBNull(1) ? null : reader.GetInt64(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetInt64(3),
            reader.GetString(4),
            reader.GetString(5),
            !reader.IsDBNull(6) && !reader.IsDBNull(7),
            reader.GetInt32(8));
}
