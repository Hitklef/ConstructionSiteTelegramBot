using IBK.Bots.Core.Data;
using IBK.Bots.Staffing.Application.Abstractions;
using IBK.Bots.Staffing.Domain;
using Npgsql;
using NpgsqlTypes;

namespace IBK.Bots.Staffing.Infrastructure.Persistence;

/// <summary>
/// <c>staffing.reports</c> and <c>staffing.report_people</c> (DB_SCHEMA §3). The one interesting method is
/// <see cref="SubmitAsync"/>: superseding the old report and writing the new one is a single transaction, because
/// the partial unique index would refuse two current rows and because a half-applied replacement is exactly the
/// thing the office would never notice and never forgive.
/// </summary>
internal sealed class ReportStore(IDatabaseConnections connections) : IReportStore
{
    private const string Reports = "staffing.reports";

    private const string People = "staffing.report_people";

    private const string Columns =
        "id, object_id, user_id, work_date, submitted_at, status, superseded_by, cancelled_at, cancelled_by, people_count";

    private static readonly string SupersedeSql = $"""
        UPDATE {Reports} SET status = '{ReportStatuses.Superseded}'
        WHERE object_id = @object_id AND work_date = @work_date AND status = '{ReportStatuses.Current}'
        RETURNING {Columns}
        """;

    private static readonly string InsertSql = $"""
        INSERT INTO {Reports}
            (object_id, user_id, work_date, submitted_at, status, people_count, source_bot_id, source_chat_id, source_message_id, created_at)
        VALUES (@object_id, @user_id, @work_date, @now, '{ReportStatuses.Current}', @people_count, @bot_id, @chat_id, @message_id, @now)
        RETURNING {Columns}
        """;

    private static readonly string LinkSql = $"UPDATE {Reports} SET superseded_by = @new_id WHERE id = @old_id";

    private static readonly string InsertPersonSql = $"""
        INSERT INTO {People} (report_id, position, name_raw, name_normalized)
        VALUES (@report_id, @position, @name_raw, @name_normalized)
        """;

    private static readonly string FindSql = $"SELECT {Columns} FROM {Reports} WHERE id = @id";

    private static readonly string CurrentSql = $"""
        SELECT {Columns} FROM {Reports}
        WHERE object_id = @object_id AND work_date = @work_date AND status = '{ReportStatuses.Current}'
        """;

    private static readonly string PreviousSql = $"""
        SELECT {Columns} FROM {Reports}
        WHERE object_id = @object_id AND user_id = @user_id AND work_date < @before AND status <> '{ReportStatuses.Cancelled}'
        ORDER BY work_date DESC, id DESC
        LIMIT 1
        """;

    private static readonly string OfDaySql = $"""
        SELECT {Columns} FROM {Reports}
        WHERE user_id = @user_id AND work_date = @work_date
        ORDER BY id DESC
        """;

    private static readonly string HasAnySql = $"""
        SELECT 1 FROM {Reports}
        WHERE user_id = @user_id AND work_date = @work_date AND status = '{ReportStatuses.Current}'
        LIMIT 1
        """;

    private static readonly string CancelSql = $"""
        UPDATE {Reports} SET status = '{ReportStatuses.Cancelled}', cancelled_at = @now, cancelled_by = @by
        WHERE id = @id AND status = '{ReportStatuses.Current}'
        """;

    private static readonly string PeopleSql = $"""
        SELECT report_id, position, name_raw, name_normalized FROM {People}
        WHERE report_id = ANY(@ids)
        ORDER BY report_id, position
        """;

    public async Task<ReportWrite> SubmitAsync(NewReport report, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);

        DateTime utcNow = now.UtcDateTime;
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);

        // The day's current report steps aside first: after this statement the partial unique index is free again.
        StaffingReport? replaced;
        await using (NpgsqlCommand supersede = new(SupersedeSql, connection, transaction))
        {
            supersede.Parameters.AddWithValue("object_id", report.ObjectId);
            supersede.Parameters.AddWithValue("work_date", NpgsqlDbType.Date, report.WorkDate);
            await using NpgsqlDataReader reader = await supersede.ExecuteReaderAsync(cancellationToken);
            replaced = await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
        }

        StaffingReport written;
        await using (NpgsqlCommand insert = new(InsertSql, connection, transaction))
        {
            insert.Parameters.AddWithValue("object_id", report.ObjectId);
            insert.Parameters.AddWithValue("user_id", report.UserId);
            insert.Parameters.AddWithValue("work_date", NpgsqlDbType.Date, report.WorkDate);
            insert.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, utcNow);
            insert.Parameters.AddWithValue("people_count", report.People.Count);
            insert.Parameters.AddWithValue("bot_id", report.BotId);
            insert.Parameters.AddWithValue("chat_id", report.ChatId);
            insert.Parameters.AddWithValue("message_id", report.MessageId);
            await using NpgsqlDataReader reader = await insert.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            written = Read(reader);
        }

        int position = 1;
        foreach (PersonName person in report.People)
        {
            await using NpgsqlCommand insert = new(InsertPersonSql, connection, transaction);
            insert.Parameters.AddWithValue("report_id", written.Id);
            insert.Parameters.AddWithValue("position", position);
            insert.Parameters.AddWithValue("name_raw", person.Display);
            insert.Parameters.AddWithValue("name_normalized", person.Normalized);
            await insert.ExecuteNonQueryAsync(cancellationToken);
            position++;
        }

        if (replaced is not null)
        {
            await using NpgsqlCommand link = new(LinkSql, connection, transaction);
            link.Parameters.AddWithValue("new_id", written.Id);
            link.Parameters.AddWithValue("old_id", replaced.Id);
            await link.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        IReadOnlyList<ReportPerson> people =
            [.. report.People.Select(static (person, index) => new ReportPerson(index + 1, person.Display, person.Normalized))];
        return new ReportWrite(
            written with { People = people },
            replaced is null ? null : replaced with { Status = ReportStatuses.Superseded, SupersededBy = written.Id, People = await PeopleOfAsync(replaced.Id, cancellationToken) });
    }

    public async Task<StaffingReport?> FindAsync(long id, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(FindSql, connection);
        command.Parameters.AddWithValue("id", id);
        return await SingleAsync(connection, command, cancellationToken);
    }

    public async Task<StaffingReport?> CurrentAsync(long objectId, DateOnly workDate, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(CurrentSql, connection);
        command.Parameters.AddWithValue("object_id", objectId);
        command.Parameters.AddWithValue("work_date", NpgsqlDbType.Date, workDate);
        return await SingleAsync(connection, command, cancellationToken);
    }

    public async Task<StaffingReport?> PreviousAsync(long objectId, long userId, DateOnly before, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(PreviousSql, connection);
        command.Parameters.AddWithValue("object_id", objectId);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("before", NpgsqlDbType.Date, before);
        return await SingleAsync(connection, command, cancellationToken);
    }

    public async Task<IReadOnlyList<StaffingReport>> OfDayAsync(long userId, DateOnly workDate, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        List<StaffingReport> reports = [];
        await using (NpgsqlCommand command = new(OfDaySql, connection))
        {
            command.Parameters.AddWithValue("user_id", userId);
            command.Parameters.AddWithValue("work_date", NpgsqlDbType.Date, workDate);
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                reports.Add(Read(reader));
            }
        }

        return reports.Count == 0 ? reports : await WithPeopleAsync(connection, reports, cancellationToken);
    }

    public async Task<bool> HasAnyAsync(long userId, DateOnly workDate, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(HasAnySql, connection);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("work_date", NpgsqlDbType.Date, workDate);
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    public async Task<bool> CancelAsync(long id, long byUserId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(CancelSql, connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("by", byUserId);
        command.Parameters.AddWithValue("now", NpgsqlDbType.TimestampTz, now.UtcDateTime);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    private async Task<IReadOnlyList<ReportPerson>> PeopleOfAsync(long reportId, CancellationToken cancellationToken)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(PeopleSql, connection);
        command.Parameters.AddWithValue("ids", new[] { reportId });
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        List<ReportPerson> people = [];
        while (await reader.ReadAsync(cancellationToken))
        {
            people.Add(new ReportPerson(reader.GetInt32(1), reader.GetString(2), reader.GetString(3)));
        }

        return people;
    }

    private static async Task<StaffingReport?> SingleAsync(NpgsqlConnection connection, NpgsqlCommand command, CancellationToken cancellationToken)
    {
        StaffingReport? report;
        await using (NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            report = await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
        }

        return report is null ? null : (await WithPeopleAsync(connection, [report], cancellationToken))[0];
    }

    /// <summary>The names of several reports in one query — a day's list is one round trip, not one per report.</summary>
    private static async Task<IReadOnlyList<StaffingReport>> WithPeopleAsync(
        NpgsqlConnection connection,
        IReadOnlyList<StaffingReport> reports,
        CancellationToken cancellationToken)
    {
        Dictionary<long, List<ReportPerson>> people = [];
        await using (NpgsqlCommand command = new(PeopleSql, connection))
        {
            command.Parameters.AddWithValue("ids", reports.Select(static report => report.Id).ToArray());
            await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                long reportId = reader.GetInt64(0);
                if (!people.TryGetValue(reportId, out List<ReportPerson>? list))
                {
                    list = [];
                    people[reportId] = list;
                }

                list.Add(new ReportPerson(reader.GetInt32(1), reader.GetString(2), reader.GetString(3)));
            }
        }

        return [.. reports.Select(report => report with { People = people.GetValueOrDefault(report.Id, []) })];
    }

    private static StaffingReport Read(NpgsqlDataReader reader) =>
        new(
            reader.GetInt64(0),
            reader.GetInt64(1),
            reader.GetInt64(2),
            reader.GetFieldValue<DateOnly>(3),
            reader.GetFieldValue<DateTimeOffset>(4),
            reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetInt64(6),
            reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7),
            reader.IsDBNull(8) ? null : reader.GetInt64(8),
            reader.GetInt32(9),
            []);
}
