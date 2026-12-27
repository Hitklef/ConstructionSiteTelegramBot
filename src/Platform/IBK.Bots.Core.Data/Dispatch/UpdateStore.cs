using IBK.Bots.Core.Abstractions.Telegram;
using Npgsql;
using NpgsqlTypes;

namespace IBK.Bots.Core.Data.Dispatch;

/// <summary>
/// <c>core.tg_updates</c> as the dispatcher uses it (plan/07 §4). Three statements, all parameterised, all on the
/// runtime pool: claim, complete, purge. It is plain Npgsql rather than EF because it sits on the hottest path in the
/// platform — one round trip per update, before anything else happens — and because the claim is an
/// <c>ON CONFLICT DO NOTHING</c>, which is the whole of the dedup: the database decides who saw the update first, so
/// two containers polling the same bot cannot both handle it.
/// </summary>
public sealed class UpdateStore(IDatabaseConnections connections)
{
    private const string Table = CoreDbContext.SchemaName + ".tg_updates";

    private static readonly string ClaimSql = $"""
        INSERT INTO {Table} (bot_id, update_id, received_at, chat_id, tg_user_id, kind, correlation_id)
        VALUES (@bot_id, @update_id, @received_at, @chat_id, @tg_user_id, @kind, @correlation_id)
        ON CONFLICT (bot_id, update_id) DO NOTHING
        """;

    private static readonly string CompleteSql = $"""
        UPDATE {Table}
        SET handled_at = @handled_at, duration_ms = @duration_ms, error_code = @error_code
        WHERE bot_id = @bot_id AND update_id = @update_id
        """;

    private static readonly string PurgeSql = $"DELETE FROM {Table} WHERE received_at < @before";

    private static readonly string CountSql = $"SELECT count(*) FROM {Table} WHERE bot_id = @bot_id";

    /// <summary>
    /// Records that this update is ours to handle. <see langword="false"/> means somebody already has it — a
    /// redelivery, or another container — and the caller drops it without a word to the user.
    /// </summary>
    public async Task<bool> TryClaimAsync(long botId, IncomingUpdate update, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(ClaimSql, connection);
        command.Parameters.AddWithValue("bot_id", botId);
        command.Parameters.AddWithValue("update_id", update.UpdateId);
        command.Parameters.AddWithValue("received_at", NpgsqlDbType.TimestampTz, DateTimeOffset.UtcNow);
        command.Parameters.AddWithValue("chat_id", update.ChatId);
        command.Parameters.AddWithValue("tg_user_id", update.TelegramUserId);
        command.Parameters.AddWithValue("kind", Describe(update.Kind));
        command.Parameters.AddWithValue("correlation_id", NpgsqlDbType.Uuid, correlationId);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    /// <summary>Writes down what happened to the update: how long it took and, if it failed, the event code it became.</summary>
    public async Task CompleteAsync(long botId, long updateId, TimeSpan duration, string? errorCode, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(CompleteSql, connection);
        command.Parameters.AddWithValue("handled_at", NpgsqlDbType.TimestampTz, DateTimeOffset.UtcNow);
        command.Parameters.AddWithValue("duration_ms", (int)Math.Min(int.MaxValue, duration.TotalMilliseconds));
        command.Parameters.AddWithValue("error_code", NpgsqlDbType.Text, (object?)errorCode ?? DBNull.Value);
        command.Parameters.AddWithValue("bot_id", botId);
        command.Parameters.AddWithValue("update_id", updateId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Drops the trace older than the retention window (<c>tg_updates.retention_days</c>).</summary>
    public async Task<int> PurgeBeforeAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(PurgeSql, connection);
        command.Parameters.AddWithValue("before", NpgsqlDbType.TimestampTz, before);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>How many updates of this bot are on record; the tests and the digest read it.</summary>
    public async Task<int> CountAsync(long botId, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(CountSql, connection);
        command.Parameters.AddWithValue("bot_id", botId);
        return (int)(long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>The short name of a kind as it is stored — lower case, the platform's own vocabulary.</summary>
    public static string Describe(IncomingKind kind) => kind switch
    {
        IncomingKind.Text => "text",
        IncomingKind.Command => "command",
        IncomingKind.Photo => "photo",
        IncomingKind.Document => "document",
        IncomingKind.Contact => "contact",
        IncomingKind.Callback => "callback",
        _ => "unknown",
    };
}
