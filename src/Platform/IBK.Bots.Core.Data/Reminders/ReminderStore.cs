using IBK.Bots.Core.Abstractions.Reminders;
using Npgsql;
using NpgsqlTypes;

namespace IBK.Bots.Core.Data.Reminders;

/// <summary>What one delivery row says, for the button that was drawn on it.</summary>
/// <param name="Id">Row id — what <c>rm:start:&lt;id&gt;</c> carries.</param>
/// <param name="RuleId">The rule behind it.</param>
/// <param name="ModuleCode">Whose reminder it was.</param>
/// <param name="Kind">The reminder kind, which knows what to open.</param>
/// <param name="UserId">Who it was for; the press is authorised against this.</param>
/// <param name="ObjectId">The object it was about, when it had one.</param>
/// <param name="ForDate">The Kyiv day it was about.</param>
public sealed record ReminderDeliveryInfo(
    long Id,
    long RuleId,
    string ModuleCode,
    string Kind,
    long UserId,
    long? ObjectId,
    DateOnly ForDate);

/// <summary>
/// <c>core.reminder_rules</c> and <c>core.reminder_deliveries</c> (DB_SCHEMA §1.6). Plain Npgsql, because the one
/// statement that matters here cannot be written in EF: claiming a delivery is an insert that must lose quietly when
/// somebody else already made it.
/// <para>
/// That insert is the whole guarantee of "one reminder per rule per day per person". The evaluator may run every
/// minute, in two containers at once, or again after a crash halfway through — and a person still hears once,
/// because the second insert hits the unique index and returns nothing rather than a second message.
/// </para>
/// </summary>
public sealed class ReminderStore(IDatabaseConnections connections)
{
    private const string Rules = CoreDbContext.SchemaName + ".reminder_rules";

    private const string Deliveries = CoreDbContext.SchemaName + ".reminder_deliveries";

    private const string RuleColumns =
        "id, module_code, kind, scope_type, scope_id, time_local, days_of_week, only_if_missing, status";

    private static readonly string InsertRuleSql = $"""
        INSERT INTO {Rules} (module_code, kind, scope_type, scope_id, time_local, days_of_week, only_if_missing, status, created_by, created_at, updated_at)
        VALUES (@module_code, @kind, @scope_type, @scope_id, @time_local, @days, @only_if_missing, @status, @created_by, @now, @now)
        RETURNING {RuleColumns}
        """;

    private static readonly string SetStatusSql = $"""
        UPDATE {Rules} SET status = @status, updated_at = @now WHERE id = @id RETURNING {RuleColumns}
        """;

    private static readonly string FindRuleSql = $"SELECT {RuleColumns} FROM {Rules} WHERE id = @id";

    private static readonly string ListSql = $"""
        SELECT {RuleColumns} FROM {Rules}
        WHERE status <> '{ReminderStatuses.Deleted}' AND (@module_code IS NULL OR module_code = @module_code)
        ORDER BY id DESC
        """;

    private static readonly string DueSql = $"""
        SELECT {RuleColumns} FROM {Rules}
        WHERE status = '{ReminderStatuses.Active}' AND time_local <= @time_local
        ORDER BY id
        """;

    /// <summary>
    /// The claim. <c>ON CONFLICT DO NOTHING</c> against the unique index means the loser of a race gets no row back
    /// and therefore sends nothing — which is what makes running the evaluator twice harmless.
    /// </summary>
    private static readonly string ClaimDeliverySql = $"""
        INSERT INTO {Deliveries} (rule_id, for_date, user_id, object_id, sent_at, outcome)
        VALUES (@rule_id, @for_date, @user_id, @object_id, @now, @outcome)
        ON CONFLICT DO NOTHING
        RETURNING id
        """;

    private static readonly string AttachNotificationSql =
        $"UPDATE {Deliveries} SET notification_id = @notification_id, outcome = @outcome WHERE id = @id";

    private static readonly string DropDeliverySql = $"DELETE FROM {Deliveries} WHERE id = @id";

    private static readonly string DeliverySql = $"""
        SELECT d.id, d.rule_id, r.module_code, r.kind, d.user_id, d.object_id, d.for_date
        FROM {Deliveries} AS d
        JOIN {Rules} AS r ON r.id = d.rule_id
        WHERE d.id = @id
        """;

    private static readonly string StatisticsSql = $"""
        SELECT
            count(*) FILTER (WHERE outcome = '{ReminderOutcomes.Sent}') AS sent,
            count(*) FILTER (WHERE outcome = '{ReminderOutcomes.SkippedDone}') AS skipped_done,
            max(sent_at) FILTER (WHERE outcome = '{ReminderOutcomes.Sent}') AS last_sent_at
        FROM {Deliveries} WHERE rule_id = @rule_id
        """;

    public async Task<ReminderRule> CreateAsync(NewReminderRule rule, long? actorUserId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(rule);

        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(InsertRuleSql, connection);
        command.Parameters.AddWithValue("module_code", rule.ModuleCode);
        command.Parameters.AddWithValue("kind", rule.Kind);
        command.Parameters.AddWithValue("scope_type", rule.ScopeType);
        command.Parameters.AddWithValue("scope_id", rule.ScopeId);
        command.Parameters.AddWithValue("time_local", NpgsqlDbType.Time, rule.TimeLocal);
        command.Parameters.AddWithValue("days", NpgsqlDbType.Array | NpgsqlDbType.Integer, (rule.DaysOfWeek ?? []).ToArray());
        command.Parameters.AddWithValue("only_if_missing", rule.OnlyIfMissing);
        command.Parameters.AddWithValue("status", ReminderStatuses.Active);
        command.Parameters.AddWithValue("created_by", NpgsqlDbType.Bigint, (object?)actorUserId ?? DBNull.Value);
        command.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, Utc(now));

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return Read(reader);
    }

    /// <summary><see langword="null"/> when no such rule; the caller turns that into a typed failure.</summary>
    public async Task<ReminderRule?> SetStatusAsync(long ruleId, string status, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(SetStatusSql, connection);
        command.Parameters.AddWithValue("id", ruleId);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, Utc(now));
        return await SingleAsync(command, cancellationToken);
    }

    public async Task<ReminderRule?> FindAsync(long ruleId, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(FindRuleSql, connection);
        command.Parameters.AddWithValue("id", ruleId);
        return await SingleAsync(command, cancellationToken);
    }

    public async Task<IReadOnlyList<ReminderRule>> ListAsync(string? moduleCode, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(ListSql, connection);
        command.Parameters.AddWithValue("module_code", NpgsqlDbType.Text, (object?)moduleCode ?? DBNull.Value);
        return await ManyAsync(command, cancellationToken);
    }

    /// <summary>Every active rule whose local time has already passed today; the day of week is the caller's filter.</summary>
    public async Task<IReadOnlyList<ReminderRule>> DueAsync(TimeOnly localTime, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(DueSql, connection);
        command.Parameters.AddWithValue("time_local", NpgsqlDbType.Time, localTime);
        return await ManyAsync(command, cancellationToken);
    }

    /// <summary>
    /// Takes this person's one delivery for this rule today, or <see langword="null"/> when somebody already has it.
    /// </summary>
    public async Task<long?> ClaimDeliveryAsync(
        long ruleId,
        DateOnly forDate,
        long userId,
        long? objectId,
        string outcome,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(ClaimDeliverySql, connection);
        command.Parameters.AddWithValue("rule_id", ruleId);
        command.Parameters.AddWithValue("for_date", NpgsqlDbType.Date, forDate);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("object_id", NpgsqlDbType.Bigint, (object?)objectId ?? DBNull.Value);
        command.Parameters.AddWithValue("outcome", outcome);
        command.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, Utc(now));
        return await command.ExecuteScalarAsync(cancellationToken) is long id ? id : null;
    }

    /// <summary>Ties the delivery to the outbox row it became, once there is one.</summary>
    public async Task AttachNotificationAsync(long deliveryId, long? notificationId, string outcome, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(AttachNotificationSql, connection);
        command.Parameters.AddWithValue("id", deliveryId);
        command.Parameters.AddWithValue("notification_id", NpgsqlDbType.Bigint, (object?)notificationId ?? DBNull.Value);
        command.Parameters.AddWithValue("outcome", outcome);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// Gives the claim back when the message could not be queued. Without this a failed send would have spent the
    /// person's one reminder of the day on nothing, and the retry would find the row already there and stay quiet.
    /// </summary>
    public async Task ReleaseDeliveryAsync(long deliveryId, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(DropDeliverySql, connection);
        command.Parameters.AddWithValue("id", deliveryId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>What a pressed button refers to, or <see langword="null"/> when it refers to nothing any more.</summary>
    public async Task<ReminderDeliveryInfo?> DeliveryAsync(long deliveryId, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(DeliverySql, connection);
        command.Parameters.AddWithValue("id", deliveryId);

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new ReminderDeliveryInfo(
            reader.GetInt64(0),
            reader.GetInt64(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetInt64(4),
            reader.IsDBNull(5) ? null : reader.GetInt64(5),
            reader.GetFieldValue<DateOnly>(6));
    }

    public async Task<ReminderStatistics> StatisticsAsync(long ruleId, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(StatisticsSql, connection);
        command.Parameters.AddWithValue("rule_id", ruleId);

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return new ReminderStatistics(ruleId, 0, 0, null);
        }

        return new ReminderStatistics(
            ruleId,
            (int)reader.GetInt64(0),
            (int)reader.GetInt64(1),
            reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2));
    }

    private static async Task<ReminderRule?> SingleAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    private static async Task<IReadOnlyList<ReminderRule>> ManyAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        List<ReminderRule> rules = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rules.Add(Read(reader));
        }

        return rules;
    }

    private static ReminderRule Read(NpgsqlDataReader reader) =>
        new(
            reader.GetInt64(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetInt64(4),
            reader.GetFieldValue<TimeOnly>(5),
            reader.GetFieldValue<int[]>(6),
            reader.GetBoolean(7),
            reader.GetString(8));

    /// <summary>
    /// Everything this table holds is UTC (ARCHITECTURE §4), and Npgsql refuses any other offset outright. The values
    /// that arrive here do not all come from the clock: a cron's next occurrence is worked out in Kyiv and carries
    /// Kyiv's offset, which is the same instant and the wrong thing to hand a driver. One conversion, at the edge.
    /// </summary>
    private static DateTimeOffset Utc(DateTimeOffset instant) => instant.ToUniversalTime();
}
