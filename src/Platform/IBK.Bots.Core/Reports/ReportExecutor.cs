using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Data;
using IBK.Bots.Core.Data.Migrations;
using Npgsql;
using NpgsqlTypes;

namespace IBK.Bots.Core.Reports;

/// <summary>
/// Running a report (plan/19 §4): the <c>ReportsReadOnly</c> connection, a read-only transaction, the statement
/// timeout, and the function's arguments passed as typed parameters in the order its questions are asked. Nothing
/// here is ever concatenated — not the arguments, and not the function name, which is checked against the catalogue
/// the seeder wrote before it becomes part of a statement (SECURITY §2).
/// </summary>
public sealed class ReportExecutor(IDatabaseConnections connections, IClock clock) : IReportExecutor
{
    /// <summary>plan/19 §4 / R10: a report that has not answered in this long is not going to.</summary>
    public const int TimeoutSeconds = 5;

    public async Task<bool> AnyAsync(ReportInfo report, ReportAnswers answers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);

        try
        {
            await using NpgsqlDataSource source = connections.CreateReportsReadOnly();
            await using NpgsqlConnection connection = await source.OpenConnectionAsync(cancellationToken);
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);
            await LimitAsync(connection, transaction, cancellationToken);

            await using NpgsqlCommand command = new($"SELECT EXISTS (SELECT 1 FROM {Call(report)})", connection, transaction);
            Bind(command, report, answers);
            return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
        }
        catch (NpgsqlException)
        {
            // The probe is a courtesy before the run, not a verdict: a timeout or a database error here is answered by
            // the run itself, which records it as a run with its status (until 2026-10-02 the exception left the step
            // with no run row and the engine's generic failure instead of «report.timeout»).
            return true;
        }
    }

    public async Task<ReportResult> RunAsync(ReportInfo report, ReportAnswers answers, string language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);

        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            await using NpgsqlDataSource source = connections.CreateReportsReadOnly();
            await using NpgsqlConnection connection = await source.OpenConnectionAsync(cancellationToken);
            await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync(cancellationToken);
            await LimitAsync(connection, transaction, cancellationToken);

            IReadOnlyList<ReportColumn> columns = await ColumnsAsync(connection, transaction, report, cancellationToken);

            // One row more than the limit, so "there was more" is a fact and not an assumption.
            await using NpgsqlCommand command = new(
                string.Create(CultureInfo.InvariantCulture, $"SELECT * FROM {Call(report)} LIMIT {report.RowLimit + 1}"),
                connection,
                transaction);
            Bind(command, report, answers);

            List<IReadOnlyList<ReportCell>> rows = [];
            bool truncated = false;
            await using (NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken))
            {
                List<ReportColumn> resolved = Align(columns, reader, language);
                while (await reader.ReadAsync(cancellationToken))
                {
                    if (rows.Count == report.RowLimit)
                    {
                        truncated = true;
                        break;
                    }

                    rows.Add(ReportValues.Row(reader, resolved, language));
                }

                columns = resolved;
            }

            int duration = Elapsed(started);
            return rows.Count == 0
                ? new ReportResult(null, new ReportFailure(ReportRunStatuses.Empty), duration)
                : new ReportResult(
                    new ReportTable(
                        report.Code,
                        string.Empty,
                        string.Empty,
                        columns,
                        rows,
                        ReportValues.Totals(columns, rows, language),
                        truncated,
                        clock.UtcNow),
                    null,
                    duration);
        }
        catch (PostgresException failure)
        {
            // 57014 is "query_canceled" — which under this role means the statement timeout ran out (plan/19 §4).
            string status = failure.SqlState == PostgresErrorCodes.QueryCanceled ? ReportRunStatuses.Timeout : ReportRunStatuses.Failed;
            return new ReportResult(null, new ReportFailure(status, failure.MessageText), Elapsed(started));
        }
        catch (NpgsqlException failure)
        {
            return new ReportResult(null, new ReportFailure(ReportRunStatuses.Failed, failure.Message), Elapsed(started));
        }
    }

    public async Task<(DateOnly First, DateOnly Last)> BoundsAsync(ReportParameter parameter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(parameter);

        await using NpgsqlDataSource source = connections.CreateReportsReadOnly();
        await using NpgsqlConnection connection = await source.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(
            $"SELECT {ReportFunctions.FirstRecordDate}(@schema, @table, @column), {ReportFunctions.LastRecordDate}(@schema, @table, @column)",
            connection);
        // Typed, because all three are null for a report that did not say where its days live.
        command.Parameters.Add(new NpgsqlParameter("schema", NpgsqlDbType.Text) { Value = (object?)parameter.Source?.Schema ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("table", NpgsqlDbType.Text) { Value = (object?)parameter.Source?.Table ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("column", NpgsqlDbType.Text) { Value = (object?)parameter.Source?.Column ?? DBNull.Value });

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? (reader.GetFieldValue<DateOnly>(0), reader.GetFieldValue<DateOnly>(1))
            : (DateOnly.FromDateTime(clock.UtcNow.UtcDateTime), DateOnly.FromDateTime(clock.UtcNow.UtcDateTime));
    }

    private static int Elapsed(long started) =>
        (int)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;

    /// <summary>The call, with one placeholder per argument — never a value, and never a name from outside.</summary>
    private static string Call(ReportInfo report)
    {
        int count = Arguments(report);
        string placeholders = string.Join(", ", Enumerable.Range(1, count).Select(static index => "$" + index.ToString(CultureInfo.InvariantCulture)));
        return $"{Identifier(report.FunctionName)}({placeholders})";
    }

    /// <summary>How many arguments the function takes: one per question, and two for a period.</summary>
    private static int Arguments(ReportInfo report) =>
        report.Parameters.Sum(static parameter => parameter.Type == ReportParameterTypes.DateRange ? 2 : 1);

    /// <summary>
    /// The function name, quoted as two identifiers. It comes from a row the seeder wrote from a definition the
    /// catalogue checked, and it is still quoted here: a name that reaches a statement unquoted is a habit, and the
    /// habit is what eventually meets a name from somewhere else (SECURITY §2).
    /// </summary>
    private static string Identifier(string functionName)
    {
        int dot = functionName.IndexOf('.', StringComparison.Ordinal);
        string schema = dot > 0 ? functionName[..dot] : "reports";
        string name = dot > 0 ? functionName[(dot + 1)..] : functionName;
        return $"\"{schema.Replace("\"", "\"\"", StringComparison.Ordinal)}\".\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }

    private static async Task LimitAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = new(
            string.Create(CultureInfo.InvariantCulture, $"SET LOCAL statement_timeout = '{TimeoutSeconds}s'"),
            connection,
            transaction);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// The answers as typed parameters, in the order the report asks its questions — which is the order the function
    /// declares its arguments (plan/19 §4). A question nobody answered is passed as <see langword="null"/>, which
    /// every report function in this solution reads as "усі".
    /// </summary>
    private static void Bind(NpgsqlCommand command, ReportInfo report, ReportAnswers answers)
    {
        ArgumentNullException.ThrowIfNull(answers);

        foreach (ReportParameter parameter in report.Parameters.OrderBy(static parameter => parameter.SortOrder))
        {
            switch (parameter.Type)
            {
                case ReportParameterTypes.Date:
                    Add(command, NpgsqlDbType.Date, answers.Day(parameter.Code));
                    break;
                case ReportParameterTypes.DateRange:
                    (DateOnly? from, DateOnly? to) = answers.Range(parameter.Code);
                    Add(command, NpgsqlDbType.Date, from);
                    Add(command, NpgsqlDbType.Date, to);
                    break;
                case ReportParameterTypes.ObjectMulti:
                case ReportParameterTypes.ForemanMulti:
                    Add(command, NpgsqlDbType.Array | NpgsqlDbType.Bigint, answers.Ids(parameter.Code)?.ToArray());
                    break;
                case ReportParameterTypes.Number:
                    Add(command, NpgsqlDbType.Numeric, answers.Number(parameter.Code));
                    break;
                case ReportParameterTypes.Bool:
                    Add(command, NpgsqlDbType.Boolean, answers.Flag(parameter.Code));
                    break;
                case ReportParameterTypes.IncidentCode:
                    // The person types EX-3F7K and the filter line keeps it; the function is given the record it
                    // means. Decoding it here rather than in SQL keeps one implementation of the alphabet, in the
                    // one place that already has it (plan/06 §4).
                    Add(command, NpgsqlDbType.Bigint, IncidentCode.Decode(answers.Text(parameter.Code)));
                    break;
                default:
                    Add(command, NpgsqlDbType.Text, answers.Text(parameter.Code));
                    break;
            }
        }
    }

    private static void Add(NpgsqlCommand command, NpgsqlDbType type, object? value) =>
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = type, Value = value ?? DBNull.Value });

    /// <summary>The labels and formats, read off the function's own <c>COMMENT</c> (DB_SCHEMA §5).</summary>
    private static async Task<IReadOnlyList<ReportColumn>> ColumnsAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        ReportInfo report,
        CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = new(
            """
            SELECT obj_description(p.oid, 'pg_proc')
            FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace
            WHERE n.nspname || '.' || p.proname = @name
            LIMIT 1
            """,
            connection,
            transaction);
        command.Parameters.AddWithValue("name", report.FunctionName);
        object? comment = await command.ExecuteScalarAsync(cancellationToken);
        return ReportValues.Describe(comment as string);
    }

    /// <summary>
    /// The comment describes the columns; the reader knows which ones actually came back and in what order. The
    /// reader wins — a comment that has fallen behind its function is a stale label, not a broken report.
    /// </summary>
    private static List<ReportColumn> Align(IReadOnlyList<ReportColumn> described, NpgsqlDataReader reader, string language)
    {
        List<ReportColumn> columns = [];
        for (int index = 0; index < reader.FieldCount; index++)
        {
            string name = reader.GetName(index);
            ReportColumn? known = described.FirstOrDefault(column => column.Name == name);
            columns.Add(known ?? new ReportColumn(name, ReportValues.Humanise(name), ReportValues.Guess(reader.GetFieldType(index), name)));
        }

        return columns;
    }
}
