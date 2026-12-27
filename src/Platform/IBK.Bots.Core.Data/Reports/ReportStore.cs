using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Reports;
using Npgsql;

namespace IBK.Bots.Core.Data.Reports;

/// <summary>
/// <c>core.reports</c>, <c>core.report_parameters</c> and <c>core.report_runs</c> (DB_SCHEMA §1.8). Plain Npgsql on
/// the runtime connection: the catalogue is a handful of rows read when somebody opens 📈 Звіти, and the run row is
/// written twice — once when ▶ is pressed and once when the database answers.
/// <para>
/// The catalogue is read from the table rather than from the definitions in memory on purpose. Between deployments
/// the table is where a report can change: an administrator switches one off (part 18), and the engine must believe
/// the administrator, not the binary.
/// </para>
/// </summary>
public sealed class ReportStore(IDatabaseConnections connections, IClock clock) : IReports
{
    private const string Reports = CoreDbContext.SchemaName + ".reports";

    private const string Parameters = CoreDbContext.SchemaName + ".report_parameters";

    private const string Runs = CoreDbContext.SchemaName + ".report_runs";

    private const string RunColumns = "id, report_id, user_id, params::text, started_at, status, row_count, truncated, pdf_file_id, xlsx_file_id";

    /// <summary>
    /// The catalogue in one query: each report with its questions as one JSON array, so opening the menu is one
    /// round trip however many reports there are.
    /// </summary>
    private static readonly string CatalogueSql = $"""
        SELECT r.id, r.code, r.module_code, r.name_key, r.description_key, r.function_name,
               r.allowed_roles, r.row_limit, r.sort_order,
               coalesce(
                   (SELECT jsonb_agg(to_jsonb(p) ORDER BY p.sort_order)
                    FROM {Parameters} p WHERE p.report_id = r.id),
                   '[]'::jsonb)::text
        FROM {Reports} r
        WHERE (@active IS FALSE OR r.is_active)
          AND (@code IS NULL OR r.code = @code)
        ORDER BY r.module_code, r.sort_order, r.code
        """;

    private static readonly string StartSql = $"""
        INSERT INTO {Runs} (report_id, user_id, params, started_at, status, truncated)
        VALUES (@report_id, @user_id, @params::jsonb, @now, '{ReportRunStatuses.Running}', FALSE)
        RETURNING id
        """;

    private static readonly string FinishSql = $"""
        UPDATE {Runs}
        SET status = @status, duration_ms = @duration, row_count = @rows, truncated = @truncated, error = @error
        WHERE id = @id
        """;

    private static readonly string LastSql = $"""
        SELECT {RunColumns} FROM {Runs}
        WHERE user_id = @user_id AND report_id = @report_id AND status IN ('{ReportRunStatuses.Done}', '{ReportRunStatuses.Empty}')
        ORDER BY started_at DESC, id DESC
        LIMIT 1
        """;

    private static readonly string GetSql = $"SELECT {RunColumns} FROM {Runs} WHERE id = @id";

    public async Task<IReadOnlyList<ReportInfo>> ActiveAsync(CancellationToken cancellationToken) =>
        await ReadAsync(active: true, code: null, cancellationToken);

    public async Task<ReportInfo?> FindAsync(string code, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        IReadOnlyList<ReportInfo> found = await ReadAsync(active: false, code, cancellationToken);
        return found.Count == 0 ? null : found[0];
    }

    public async Task<long> StartAsync(long reportId, long userId, string parameters, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = connections.Runtime.CreateCommand(StartSql);
        command.Parameters.AddWithValue("report_id", reportId);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("params", parameters);
        command.Parameters.AddWithValue("now", clock.UtcNow);
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    public async Task FinishAsync(
        long runId,
        string status,
        int durationMs,
        int? rowCount,
        bool truncated,
        string? detail,
        CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = connections.Runtime.CreateCommand(FinishSql);
        command.Parameters.AddWithValue("id", runId);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("duration", durationMs);
        command.Parameters.Add(new NpgsqlParameter("rows", NpgsqlTypes.NpgsqlDbType.Integer) { Value = rowCount is { } rows ? rows : DBNull.Value });
        command.Parameters.AddWithValue("truncated", truncated);
        command.Parameters.Add(new NpgsqlParameter("error", NpgsqlTypes.NpgsqlDbType.Text) { Value = Trim(detail) ?? (object)DBNull.Value });
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<ReportRun?> LastAsync(long userId, long reportId, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = connections.Runtime.CreateCommand(LastSql);
        command.Parameters.AddWithValue("user_id", userId);
        command.Parameters.AddWithValue("report_id", reportId);
        return await OneAsync(command, cancellationToken);
    }

    public async Task<ReportRun?> GetAsync(long runId, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = connections.Runtime.CreateCommand(GetSql);
        command.Parameters.AddWithValue("id", runId);
        return await OneAsync(command, cancellationToken);
    }

    public async Task AttachAsync(long runId, string kind, long fileId, CancellationToken cancellationToken)
    {
        // The column is chosen here, from a closed vocabulary, and never built from the argument (SECURITY §2).
        string column = kind == ReportFileKinds.Xlsx ? "xlsx_file_id" : "pdf_file_id";
        await using NpgsqlCommand command = connections.Runtime.CreateCommand($"UPDATE {Runs} SET {column} = @file_id WHERE id = @id");
        command.Parameters.AddWithValue("id", runId);
        command.Parameters.AddWithValue("file_id", fileId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static string? Trim(string? detail) => detail is { Length: > 1000 } ? detail[..1000] : detail;

    private async Task<IReadOnlyList<ReportInfo>> ReadAsync(bool active, string? code, CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = connections.Runtime.CreateCommand(CatalogueSql);
        command.Parameters.AddWithValue("active", active);

        // Typed explicitly: a null parameter with no type is one PostgreSQL cannot plan around ("could not
        // determine data type of parameter"), and every optional filter in this file is sometimes null.
        command.Parameters.Add(new NpgsqlParameter("code", NpgsqlTypes.NpgsqlDbType.Text) { Value = code ?? (object)DBNull.Value });

        List<ReportInfo> reports = [];
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            reports.Add(new ReportInfo(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetString(5),
                reader.GetFieldValue<string[]>(6),
                reader.GetInt32(7),
                reader.GetInt32(8),
                ReportParameterRows.Parse(reader.GetString(9))));
        }

        return reports;
    }

    private static async Task<ReportRun?> OneAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    private static ReportRun Read(NpgsqlDataReader reader) =>
        new(
            reader.GetInt64(0),
            reader.GetInt64(1),
            reader.GetInt64(2),
            reader.GetString(3),
            reader.GetFieldValue<DateTimeOffset>(4),
            reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetInt32(6),
            reader.GetBoolean(7),
            reader.IsDBNull(8) ? null : reader.GetInt64(8),
            reader.IsDBNull(9) ? null : reader.GetInt64(9));
}

/// <summary>
/// The questions of one report, as the catalogue query hands them over: one JSON array of <c>report_parameters</c>
/// rows. Reading them here rather than in a second query is what makes opening the reports menu one round trip.
/// </summary>
internal static class ReportParameterRows
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);

    public static IReadOnlyList<ReportParameter> Parse(string json)
    {
        List<Row>? rows;
        try
        {
            rows = System.Text.Json.JsonSerializer.Deserialize<List<Row>>(json, Json);
        }
        catch (System.Text.Json.JsonException)
        {
            return [];
        }

        return rows is null
            ? []
            : [.. rows.Select(static row =>
            {
                ReportParameterOptions options = ReportParameterOptions.Read(row.Options);
                return new ReportParameter
                {
                    Code = row.Code,
                    Type = row.Type,
                    Required = row.Required,
                    DefaultRule = row.DefaultRule,
                    HintKey = row.HintKey,
                    SortOrder = row.SortOrder,
                    DependsOn = row.DependsOn,
                    Options = options.Choices,
                    Source = options.Source,
                };
            })];
    }

    /// <summary>One <c>core.report_parameters</c> row as <c>to_jsonb</c> writes it: snake case, jsonb for the options.</summary>
    private sealed record Row(
        [property: System.Text.Json.Serialization.JsonPropertyName("code")] string Code,
        [property: System.Text.Json.Serialization.JsonPropertyName("type")] string Type,
        [property: System.Text.Json.Serialization.JsonPropertyName("required")] bool Required,
        [property: System.Text.Json.Serialization.JsonPropertyName("default_rule")] string? DefaultRule,
        [property: System.Text.Json.Serialization.JsonPropertyName("hint_key")] string? HintKey,
        [property: System.Text.Json.Serialization.JsonPropertyName("sort_order")] int SortOrder,
        [property: System.Text.Json.Serialization.JsonPropertyName("depends_on")] string? DependsOn,
        [property: System.Text.Json.Serialization.JsonPropertyName("options")] System.Text.Json.Nodes.JsonNode? OptionsNode)
    {
        /// <summary>Not a property of the row: the same name as the column, kept off the wire.</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public string? Options => OptionsNode?.ToJsonString();
    }
}
