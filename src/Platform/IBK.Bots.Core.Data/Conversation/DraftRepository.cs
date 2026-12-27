using Npgsql;
using NpgsqlTypes;

namespace IBK.Bots.Core.Data.Conversation;

/// <summary>One stored draft, as the engine reads and writes it.</summary>
/// <param name="BotId">The bot instance.</param>
/// <param name="ChatId">The chat.</param>
/// <param name="UserId">Who it belongs to; <see langword="null"/> during onboarding.</param>
/// <param name="ModuleCode">The module of the flow, or <c>core</c>.</param>
/// <param name="FlowCode">Which flow.</param>
/// <param name="StepCode">Where in it.</param>
/// <param name="Draft">The flow's own values as JSON.</param>
/// <param name="Stack">The step codes behind this one, as a JSON array.</param>
/// <param name="StartedAt">When the flow began.</param>
/// <param name="ExpiresAt">When the sweeper should discard it.</param>
/// <param name="PendingQuestion">A clarification with priority over navigation, as JSON.</param>
/// <param name="ScreenMessageId">The message the current screen was sent as.</param>
public sealed record DraftRow(
    long BotId,
    long ChatId,
    long? UserId,
    string ModuleCode,
    string FlowCode,
    string StepCode,
    string Draft,
    string Stack,
    DateTimeOffset StartedAt,
    DateTimeOffset ExpiresAt,
    string? PendingQuestion,
    int? ScreenMessageId);

/// <summary>
/// <c>core.dialog_drafts</c> as the conversation engine uses it (plan/08 §4). It is plain Npgsql rather than EF for
/// the same reason <c>UpdateStore</c> is: this is written once per tap, by every person in the platform at once, so
/// the save is one statement and one round trip rather than a read followed by a write. That also makes it correct
/// without a transaction — <c>ON CONFLICT DO UPDATE</c> cannot lose a race that a read-then-write can.
/// Everything interesting about a draft (when it dies, what the person is told) belongs to the engine; this class is
/// deliberately the boring half.
/// </summary>
public sealed class DraftRepository(IDatabaseConnections connections)
{
    private const string Table = CoreDbContext.SchemaName + ".dialog_drafts";

    private const string Columns =
        "bot_id, chat_id, user_id, module_code, flow_code, step_code, draft, stack, started_at, expires_at, pending_question, screen_message_id";

    private static readonly string FindSql = $"SELECT {Columns} FROM {Table} WHERE bot_id = @bot_id AND chat_id = @chat_id";

    private static readonly string AllSql = $"SELECT {Columns} FROM {Table}";

    private static readonly string SaveSql = $"""
        INSERT INTO {Table} ({Columns}, updated_at)
        VALUES (@bot_id, @chat_id, @user_id, @module_code, @flow_code, @step_code, @draft, @stack, @started_at, @expires_at, @pending_question, @screen_message_id, @updated_at)
        ON CONFLICT (bot_id, chat_id) DO UPDATE SET
            user_id = excluded.user_id,
            module_code = excluded.module_code,
            flow_code = excluded.flow_code,
            step_code = excluded.step_code,
            draft = excluded.draft,
            stack = excluded.stack,
            expires_at = excluded.expires_at,
            pending_question = excluded.pending_question,
            screen_message_id = excluded.screen_message_id,
            updated_at = excluded.updated_at
        """;

    private static readonly string DeleteSql = $"DELETE FROM {Table} WHERE bot_id = @bot_id AND chat_id = @chat_id";

    /// <summary>The draft of one chat, or <see langword="null"/> when that chat is not in the middle of anything.</summary>
    public async Task<DraftRow?> FindAsync(long botId, long chatId, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(FindSql, connection);
        command.Parameters.AddWithValue("bot_id", botId);
        command.Parameters.AddWithValue("chat_id", chatId);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    /// <summary>Every draft there is — what the engine loads once at start so the cache is warm and complete.</summary>
    public Task<IReadOnlyList<DraftRow>> AllAsync(CancellationToken cancellationToken) =>
        ListAsync(AllSql, static _ => { }, cancellationToken);

    /// <summary>Writes the draft of one chat, inserting it or replacing it, in one statement.</summary>
    public async Task SaveAsync(DraftRow row, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(row);

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(SaveSql, connection);
        command.Parameters.AddWithValue("bot_id", row.BotId);
        command.Parameters.AddWithValue("chat_id", row.ChatId);
        command.Parameters.AddWithValue("user_id", NpgsqlDbType.Bigint, (object?)row.UserId ?? DBNull.Value);
        command.Parameters.AddWithValue("module_code", row.ModuleCode);
        command.Parameters.AddWithValue("flow_code", row.FlowCode);
        command.Parameters.AddWithValue("step_code", row.StepCode);
        command.Parameters.AddWithValue("draft", NpgsqlDbType.Jsonb, row.Draft);
        command.Parameters.AddWithValue("stack", NpgsqlDbType.Jsonb, row.Stack);
        command.Parameters.AddWithValue("started_at", NpgsqlDbType.TimestampTz, row.StartedAt);
        command.Parameters.AddWithValue("expires_at", NpgsqlDbType.TimestampTz, row.ExpiresAt);
        command.Parameters.AddWithValue("pending_question", NpgsqlDbType.Jsonb, (object?)row.PendingQuestion ?? DBNull.Value);
        command.Parameters.AddWithValue("screen_message_id", NpgsqlDbType.Integer, (object?)row.ScreenMessageId ?? DBNull.Value);
        command.Parameters.AddWithValue("updated_at", NpgsqlDbType.TimestampTz, now);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Discards the draft of one chat. <see langword="false"/> when there was nothing to discard.</summary>
    public async Task<bool> DeleteAsync(long botId, long chatId, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(DeleteSql, connection);
        command.Parameters.AddWithValue("bot_id", botId);
        command.Parameters.AddWithValue("chat_id", chatId);
        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    private async Task<IReadOnlyList<DraftRow>> ListAsync(
        string sql,
        Action<NpgsqlCommand> parameters,
        CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(sql, connection);
        parameters(command);
        List<DraftRow> rows = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(Read(reader));
        }

        return rows;
    }

    private static DraftRow Read(NpgsqlDataReader reader) => new(
        reader.GetInt64(0),
        reader.GetInt64(1),
        reader.IsDBNull(2) ? null : reader.GetInt64(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.GetString(5),
        reader.GetString(6),
        reader.GetString(7),
        reader.GetFieldValue<DateTimeOffset>(8),
        reader.GetFieldValue<DateTimeOffset>(9),
        reader.IsDBNull(10) ? null : reader.GetString(10),
        reader.IsDBNull(11) ? null : reader.GetInt32(11));
}
