using IBK.Bots.Core.Abstractions.Telegram;
using Npgsql;
using NpgsqlTypes;

namespace IBK.Bots.Core.Data.Dispatch;

/// <summary>One queued message as the worker reads it back.</summary>
/// <param name="Id">The row id.</param>
/// <param name="BotId">Which bot sends it.</param>
/// <param name="Kind">One of <c>NotificationKinds</c>.</param>
/// <param name="RecipientUserId">Who it is for, when it is for a person.</param>
/// <param name="ChatId">Where it goes, when that was decided at enqueue time.</param>
/// <param name="Payload">The <c>OutgoingMessage</c> as JSON.</param>
/// <param name="Attempts">How many times it has been taken out of the queue, this one included.</param>
/// <param name="CorrelationId">The update it came out of.</param>
public sealed record PendingNotification(
    long Id,
    long BotId,
    string Kind,
    long? RecipientUserId,
    long? ChatId,
    string Payload,
    int Attempts,
    Guid? CorrelationId);

/// <summary>One message the outbox has sent, and where it went — what a later edit of it needs.</summary>
/// <param name="RecipientUserId">Who it was for, when it was for a person.</param>
/// <param name="ChatId">The chat, when it was decided at enqueue time; a person's own chat otherwise.</param>
/// <param name="MessageId">Telegram's id of the message.</param>
public sealed record SentNotification(long? RecipientUserId, long? ChatId, long MessageId);

/// <summary>
/// <c>core.notifications</c> as the outbox worker uses it (plan/07 §4, DB_SCHEMA §1.4). Two things here are worth
/// more than they look:
/// <list type="bullet">
/// <item>the claim is a lease, not a status — it takes the rows that are due, counts the attempt and pushes
/// <c>not_before</c> forward, all in one statement. Two processes claiming at once are safe without
/// <c>SKIP LOCKED</c> (which PostgreSQL will not allow beside <c>DISTINCT ON</c>): the statement repeats its
/// <c>status</c> and <c>not_before</c> test in the <c>UPDATE</c> itself, and in read-committed isolation that test is
/// evaluated again against the row the other process just wrote — whose <c>not_before</c> is by then the lease. A
/// process that dies mid-send loses nothing either: the lease expires and the message is tried again, which is
/// exactly what <c>sent_message_id</c> makes safe.</item>
/// <item>the claim takes at most one row per chat, so a person waiting for one message never sits behind another
/// person's hundred. The per-chat spacing of one message per second is then simply "one pass per second", with no
/// timer state anywhere.</item>
/// </list>
/// </summary>
public sealed class NotificationStore(IDatabaseConnections connections)
{
    private const string Table = CoreDbContext.SchemaName + ".notifications";

    /// <summary>How long a claimed row stays invisible to other claimers before it may be retried.</summary>
    public static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);

    private static readonly string EnqueueSql = $"""
        INSERT INTO {Table}
            (bot_id, module_code, kind, recipient_user_id, chat_id, payload, dedupe_key, status, attempts, not_before, correlation_id, created_at)
        VALUES
            (@bot_id, @module_code, @kind, @recipient_user_id, @chat_id, @payload, @dedupe_key, @status, 0, @not_before, @correlation_id, @created_at)
        ON CONFLICT (dedupe_key) DO NOTHING
        RETURNING id
        """;

    private static readonly string ClaimSql = $"""
        WITH due AS (
            SELECT DISTINCT ON (coalesce(chat_id, recipient_user_id, 0)) id
            FROM {Table}
            WHERE status = @pending AND not_before <= @now
            ORDER BY coalesce(chat_id, recipient_user_id, 0), not_before, id
        )
        UPDATE {Table} AS n
        SET attempts = n.attempts + 1, not_before = @lease
        FROM (SELECT id FROM due ORDER BY id LIMIT @limit) AS picked
        WHERE n.id = picked.id AND n.status = @pending AND n.not_before <= @now
        RETURNING n.id, n.bot_id, n.kind, n.recipient_user_id, n.chat_id, n.payload, n.attempts, n.correlation_id
        """;

    private static readonly string SentSql = $"""
        UPDATE {Table}
        SET status = @status, sent_message_id = @sent_message_id, sent_at = @sent_at, last_error = NULL
        WHERE id = @id
        """;

    private static readonly string FinishedSql = $"""
        UPDATE {Table} SET status = @status, last_error = @last_error, sent_at = @sent_at WHERE id = @id
        """;

    private static readonly string RetrySql = $"""
        UPDATE {Table} SET not_before = @not_before, last_error = @last_error WHERE id = @id
        """;

    private static readonly string PurgeSql = $"""
        DELETE FROM {Table} WHERE created_at < @before AND status <> @pending
        """;

    private static readonly string CountSql = $"SELECT count(*) FROM {Table} WHERE status = @status";

    /// <summary>
    /// The message about this subject that is queued and not due yet — what a second event of a long process merges
    /// into instead of arriving on its own (NOTIFICATIONS §3.5). Only one can match: the window is short and the
    /// worker takes a row the moment it is due. Only a status-event row the worker has never claimed qualifies: a
    /// result card rescheduled after a failed send, or a row under the worker's two-minute lease (also pending with
    /// <c>not_before</c> ahead), must not be rewritten — the lease would send the old payload and lose the event
    /// (fixed 2026-10-02).
    /// </summary>
    private static readonly string PendingForSubjectSql = $"""
        SELECT id, payload FROM {Table}
        WHERE status = '{NotificationStatuses.Pending}'
          AND kind = '{NotificationKinds.StatusEvent}'
          AND attempts = 0
          AND dedupe_key LIKE @prefix
          AND not_before > @now
        ORDER BY id
        LIMIT 1
        """;

    private static readonly string RewriteSql = $"UPDATE {Table} SET payload = @payload WHERE id = @id AND status = '{NotificationStatuses.Pending}'";

    /// <summary>What went out under one key prefix — every copy of an approval's card the announcement sent.</summary>
    private static readonly string SentForPrefixSql = $"""
        SELECT recipient_user_id, chat_id, sent_message_id FROM {Table}
        WHERE status = '{NotificationStatuses.Sent}' AND dedupe_key LIKE @prefix AND sent_message_id > 0
        ORDER BY id
        """;

    /// <summary>What was queued for somebody while they had the bot blocked — offered again when they come back.</summary>
    private static readonly string BlockedForUserSql = $"""
        UPDATE {Table} SET status = '{NotificationStatuses.Pending}', not_before = @now, attempts = 0, last_error = NULL
        WHERE recipient_user_id = @user_id AND status = '{NotificationStatuses.SkippedBlocked}' AND created_at >= @since
        """;

    /// <summary>Queues one message; <see langword="null"/> when its dedupe key is already in the table.</summary>
    public async Task<long?> EnqueueAsync(
        long botId,
        Notification notification,
        string payload,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(notification);
        ArgumentNullException.ThrowIfNull(payload);

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(EnqueueSql, connection);
        command.Parameters.AddWithValue("bot_id", botId);
        command.Parameters.AddWithValue("module_code", notification.ModuleCode);
        command.Parameters.AddWithValue("kind", notification.Kind);
        command.Parameters.AddWithValue("recipient_user_id", NpgsqlDbType.Bigint, (object?)notification.RecipientUserId ?? DBNull.Value);
        command.Parameters.AddWithValue("chat_id", NpgsqlDbType.Bigint, (object?)notification.ChatId ?? DBNull.Value);
        command.Parameters.AddWithValue("payload", NpgsqlDbType.Jsonb, payload);
        command.Parameters.AddWithValue("dedupe_key", NpgsqlDbType.Text, (object?)notification.DedupeKey ?? DBNull.Value);
        command.Parameters.AddWithValue("status", NotificationStatuses.Pending);
        command.Parameters.AddWithValue("not_before", NpgsqlDbType.TimestampTz, notification.NotBefore ?? now);
        command.Parameters.AddWithValue("correlation_id", NpgsqlDbType.Uuid, (object?)notification.CorrelationId ?? DBNull.Value);
        command.Parameters.AddWithValue("created_at", NpgsqlDbType.TimestampTz, now);
        return await command.ExecuteScalarAsync(cancellationToken) as long?;
    }

    /// <summary>Takes up to <paramref name="limit"/> due messages, at most one per chat.</summary>
    public async Task<IReadOnlyList<PendingNotification>> ClaimAsync(int limit, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(ClaimSql, connection);
        command.Parameters.AddWithValue("pending", NotificationStatuses.Pending);
        command.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, now);
        command.Parameters.AddWithValue("lease", NpgsqlDbType.TimestampTz, now + Lease);
        command.Parameters.AddWithValue("limit", limit);

        List<PendingNotification> claimed = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            claimed.Add(new PendingNotification(
                reader.GetInt64(0),
                reader.GetInt64(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetInt64(3),
                reader.IsDBNull(4) ? null : reader.GetInt64(4),
                reader.GetString(5),
                reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetGuid(7)));
        }

        return claimed;
    }

    /// <summary>It went out; the message id is kept so that a retry of the same row cannot send it twice.</summary>
    public async Task MarkSentAsync(long id, long messageId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(SentSql, connection);
        command.Parameters.AddWithValue("status", NotificationStatuses.Sent);
        command.Parameters.AddWithValue("sent_message_id", messageId);
        command.Parameters.AddWithValue("sent_at", NpgsqlDbType.TimestampTz, now);
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>It will never go out: skipped, skipped because the person blocked the bot, or failed for good.</summary>
    public async Task MarkFinishedAsync(long id, string status, string? reason, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(FinishedSql, connection);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("last_error", NpgsqlDbType.Text, (object?)Shorten(reason) ?? DBNull.Value);
        command.Parameters.AddWithValue("sent_at", NpgsqlDbType.TimestampTz, now);
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Not this time: the row stays pending and comes back when the backoff has passed.</summary>
    public async Task RescheduleAsync(long id, DateTimeOffset notBefore, string? reason, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(RetrySql, connection);
        command.Parameters.AddWithValue("not_before", NpgsqlDbType.TimestampTz, notBefore);
        command.Parameters.AddWithValue("last_error", NpgsqlDbType.Text, (object?)Shorten(reason) ?? DBNull.Value);
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Drops the finished rows older than <c>notifications.retention_days</c>; pending ones are never purged.</summary>
    public async Task<int> PurgeBeforeAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(PurgeSql, connection);
        command.Parameters.AddWithValue("before", NpgsqlDbType.TimestampTz, before);
        command.Parameters.AddWithValue("pending", NotificationStatuses.Pending);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>How many rows are in one status — the queue depth for <c>/metrics</c> and the tests.</summary>
    public async Task<int> CountAsync(string status, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(CountSql, connection);
        command.Parameters.AddWithValue("status", status);
        return (int)(long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>
    /// The queued, not-yet-due message about this subject, or <see langword="null"/> when there is none. The prefix
    /// is <c>&lt;module&gt;:&lt;subject_type&gt;:&lt;subject_id&gt;:</c>, which is why Core owns the shape of a dedup
    /// key and a module never writes one.
    /// </summary>
    public async Task<(long Id, string Payload)?> PendingForSubjectAsync(string keyPrefix, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(PendingForSubjectSql, connection);
        command.Parameters.AddWithValue("prefix", keyPrefix + "%");
        command.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, now.ToUniversalTime());

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? (reader.GetInt64(0), reader.GetString(1)) : null;
    }

    /// <summary>
    /// The messages already sent under a dedupe-key prefix (plan/25 §4): how an approval finds the copies of its
    /// card the outbox put on people's phones, so a decision can turn each of them into the record of it.
    /// </summary>
    public async Task<IReadOnlyList<SentNotification>> SentForKeyPrefixAsync(string keyPrefix, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(keyPrefix);

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(SentForPrefixSql, connection);
        command.Parameters.AddWithValue("prefix", keyPrefix + "%");

        List<SentNotification> sent = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            sent.Add(new SentNotification(
                reader.IsDBNull(0) ? null : reader.GetInt64(0),
                reader.IsDBNull(1) ? null : reader.GetInt64(1),
                reader.GetInt64(2)));
        }

        return sent;
    }

    /// <summary>Replaces what a still-queued message says; how two events become one (NOTIFICATIONS §3.5).</summary>
    public async Task<bool> RewriteAsync(long id, string payload, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(RewriteSql, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("payload", NpgsqlDbType.Jsonb, payload);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    /// <summary>
    /// Offers again what was not sent while this person had the bot blocked (NOTIFICATIONS §6). Only the recent past:
    /// a status from three weeks ago is not news, it is confusion, so the caller passes how far back is worth saying.
    /// </summary>
    public async Task<int> ReleaseBlockedAsync(long userId, DateTimeOffset since, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(BlockedForUserSql, connection);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("since", NpgsqlDbType.TimestampTz, since.ToUniversalTime());
        command.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, now.ToUniversalTime());
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>The column holds 500 characters; a Telegram error can be longer and is not worth a failed update.</summary>
    private static string? Shorten(string? reason) =>
        reason is { Length: > 500 } ? reason[..500] : reason;
}
