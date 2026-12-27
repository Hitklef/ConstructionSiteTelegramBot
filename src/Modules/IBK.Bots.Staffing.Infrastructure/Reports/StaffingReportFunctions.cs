using System.Globalization;

namespace IBK.Bots.Staffing.Infrastructure.Reports;

/// <summary>
/// The three report functions of plan/14 §4, shipped by this module's migration into schema <c>reports</c>
/// (DB_SCHEMA §5): <c>SQL</c>, <c>STABLE</c>, <c>SECURITY INVOKER</c>, owned by <c>ibk_owner</c> and executed by
/// <c>ibk_reports_ro</c> — the read-only role, which is why a report can never write anything whatever the engine of
/// part 19 later does with it.
/// <para>
/// Their column names are the headers; the <c>COMMENT ON FUNCTION</c> beside each one carries the Ukrainian labels
/// and the formats the renderer uses. An array parameter left <see langword="null"/> means "all of them", which is
/// the convention every report in this solution follows.
/// </para>
/// </summary>
public static class StaffingReportFunctions
{
    public const string ByDay = "reports.staffing_by_day";

    public const string ByObject = "reports.staffing_by_object";

    public const string Audit = "reports.staffing_audit";

    /// <summary>Who worked where on one day: one row per object that has a report, the names as one cell.</summary>
    public static string ByDaySql { get; } = $"""
        CREATE OR REPLACE FUNCTION {ByDay}(p_date date, p_object_ids bigint[] DEFAULT NULL)
        RETURNS TABLE (
            object_name text,
            people_count integer,
            people text,
            foreman text,
            submitted_at timestamptz)
        LANGUAGE sql
        STABLE
        SECURITY INVOKER
        AS $$
            SELECT o.name::text,
                   r.people_count,
                   (SELECT string_agg(p.name_raw, ', ' ORDER BY p.position) FROM staffing.report_people p WHERE p.report_id = r.id)::text,
                   u.full_name::text,
                   r.submitted_at
            FROM staffing.reports r
            JOIN core.objects o ON o.id = r.object_id
            JOIN core.users u ON u.id = r.user_id
            WHERE r.work_date = p_date
              AND r.status = 'current'
              AND (p_object_ids IS NULL OR r.object_id = ANY (p_object_ids))
            ORDER BY o.name;
        $$;
        """;

    /// <summary>The same by object over a period: one row per object and day, for counting man-days.</summary>
    public static string ByObjectSql { get; } = $"""
        CREATE OR REPLACE FUNCTION {ByObject}(p_from date, p_to date, p_object_ids bigint[] DEFAULT NULL, p_user_ids bigint[] DEFAULT NULL)
        RETURNS TABLE (
            object_name text,
            work_date date,
            people_count integer,
            people text,
            foreman text)
        LANGUAGE sql
        STABLE
        SECURITY INVOKER
        AS $$
            SELECT o.name::text,
                   r.work_date,
                   r.people_count,
                   (SELECT string_agg(p.name_raw, ', ' ORDER BY p.position) FROM staffing.report_people p WHERE p.report_id = r.id)::text,
                   u.full_name::text
            FROM staffing.reports r
            JOIN core.objects o ON o.id = r.object_id
            JOIN core.users u ON u.id = r.user_id
            WHERE r.work_date BETWEEN p_from AND p_to
              AND r.status = 'current'
              AND (p_object_ids IS NULL OR r.object_id = ANY (p_object_ids))
              AND (p_user_ids IS NULL OR r.user_id = ANY (p_user_ids))
            ORDER BY o.name, r.work_date;
        $$;
        """;

    /// <summary>Everything that was ever sent, replaced or taken back — the answer to "хто це змінив і коли".</summary>
    public static string AuditSql { get; } = $"""
        CREATE OR REPLACE FUNCTION {Audit}(p_from date, p_to date, p_object_ids bigint[] DEFAULT NULL)
        RETURNS TABLE (
            object_name text,
            work_date date,
            status text,
            people_count integer,
            people text,
            foreman text,
            submitted_at timestamptz,
            replaced_by_id bigint,
            cancelled_at timestamptz,
            cancelled_by text)
        LANGUAGE sql
        STABLE
        SECURITY INVOKER
        AS $$
            SELECT o.name::text,
                   r.work_date,
                   r.status::text,
                   r.people_count,
                   (SELECT string_agg(p.name_raw, ', ' ORDER BY p.position) FROM staffing.report_people p WHERE p.report_id = r.id)::text,
                   u.full_name::text,
                   r.submitted_at,
                   r.superseded_by,
                   r.cancelled_at,
                   c.full_name::text
            FROM staffing.reports r
            JOIN core.objects o ON o.id = r.object_id
            JOIN core.users u ON u.id = r.user_id
            LEFT JOIN core.users c ON c.id = r.cancelled_by
            WHERE r.work_date BETWEEN p_from AND p_to
              AND (p_object_ids IS NULL OR r.object_id = ANY (p_object_ids))
            ORDER BY o.name, r.work_date, r.submitted_at;
        $$;
        """;

    /// <summary>The labels and formats the report engine of part 19 renders the columns with.</summary>
    public static string CommentsSql { get; } = string.Join(
        "\n",
        Comment($"{ByDay}(date, bigint[])", """
            {"object_name":{"label":"Об'єкт"},"people_count":{"label":"Людей","format":"number"},
             "people":{"label":"Хто працював"},"foreman":{"label":"Подав"},
             "submitted_at":{"label":"Коли подано","format":"datetime"}}
            """),
        Comment($"{ByObject}(date, date, bigint[], bigint[])", """
            {"object_name":{"label":"Об'єкт"},"work_date":{"label":"День","format":"date"},
             "people_count":{"label":"Людей","format":"number"},"people":{"label":"Хто працював"},
             "foreman":{"label":"Подав"}}
            """),
        Comment($"{Audit}(date, date, bigint[])", """
            {"object_name":{"label":"Об'єкт"},"work_date":{"label":"День","format":"date"},
             "status":{"label":"Стан"},"people_count":{"label":"Людей","format":"number"},
             "people":{"label":"Хто працював"},"foreman":{"label":"Подав"},
             "submitted_at":{"label":"Коли подано","format":"datetime"},
             "replaced_by_id":{"label":"Замінено звітом"},"cancelled_at":{"label":"Скасовано","format":"datetime"},
             "cancelled_by":{"label":"Скасував"}}
            """));

    /// <summary>Every statement the migration runs, in order.</summary>
    public static IReadOnlyList<string> All { get; } = [ByDaySql, ByObjectSql, AuditSql, CommentsSql];

    /// <summary>What <c>Down</c> removes.</summary>
    public static IReadOnlyList<string> Dropped { get; } =
    [
        $"DROP FUNCTION IF EXISTS {ByDay}(date, bigint[]);",
        $"DROP FUNCTION IF EXISTS {ByObject}(date, date, bigint[], bigint[]);",
        $"DROP FUNCTION IF EXISTS {Audit}(date, date, bigint[]);",
    ];

    private static string Comment(string signature, string labels) =>
        string.Create(CultureInfo.InvariantCulture, $"COMMENT ON FUNCTION {signature} IS '{Compact(labels)}';");

    /// <summary>The JSON as one line, with the quotes a SQL literal needs doubled.</summary>
    private static string Compact(string labels) =>
        string.Join(' ', labels.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Replace("'", "''", StringComparison.Ordinal);
}
