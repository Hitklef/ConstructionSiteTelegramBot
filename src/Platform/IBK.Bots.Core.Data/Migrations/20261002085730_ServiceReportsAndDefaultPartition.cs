using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IBK.Bots.Core.Data.Migrations
{
    /// <summary>
    /// Three function bodies replaced, no table touched (expand-only: a <c>CREATE OR REPLACE FUNCTION</c> with the same
    /// signature, so the version still serving during the deployment calls what it always called).
    /// <list type="bullet">
    /// <item><c>reports.core_records_by_day</c> and <c>reports.core_incident</c> compared <c>core.app_log.level</c> on the
    /// platform's <c>ErrorLevel</c> scale while the column holds Serilog's (Info is stored as 2, not 1): «Записи за
    /// днями» counted 0 records for every day and the incident report mislabelled every level. The incident report
    /// also dropped the record itself when it carried no correlation id (<c>NULL = NULL</c> in the join).</item>
    /// <item><c>core.fn_app_log_ensure_partitions</c> failed with 23514 whenever the default partition already held rows
    /// of the day — after the process was stopped for longer than the week of partitions it keeps ahead — and from
    /// then on every log line stayed in the default partition and retention dropped nothing. The function now moves
    /// those rows into the day's partition as it creates it.</item>
    /// </list>
    /// </summary>
    public partial class ServiceReportsAndDefaultPartition : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            ArgumentNullException.ThrowIfNull(migrationBuilder);

            migrationBuilder.Sql(CoreReportFunctions.IncidentSql);
            migrationBuilder.Sql(CoreReportFunctions.RecordsByDaySql);
            migrationBuilder.Sql(AppLogSchema.EnsurePartitionsSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            ArgumentNullException.ThrowIfNull(migrationBuilder);

            // The bodies as the Reports and AppLog migrations created them, frozen here.
            migrationBuilder.Sql(IncidentBefore);
            migrationBuilder.Sql(RecordsByDayBefore);
            migrationBuilder.Sql(EnsurePartitionsBefore);
        }

        private const string IncidentBefore = """
            CREATE OR REPLACE FUNCTION reports.core_incident(p_id bigint)
            RETURNS TABLE (
                at timestamptz,
                level text,
                module_code text,
                event_code text,
                message text,
                person text,
                object_name text,
                subject text,
                exception text)
            LANGUAGE sql
            STABLE
            SECURITY INVOKER
            AS $$
                WITH anchor AS (
                    SELECT l.correlation_id
                    FROM core.app_log l
                    WHERE l.id = p_id
                    LIMIT 1)
                SELECT l.at,
                       CASE l.level
                           WHEN 0 THEN 'Debug' WHEN 1 THEN 'Info' WHEN 2 THEN 'Notice'
                           WHEN 3 THEN 'Error' WHEN 4 THEN 'Critical' ELSE l.level::text
                       END::text,
                       l.module_code::text,
                       l.event_code::text,
                       l.message::text,
                       u.full_name::text,
                       o.name::text,
                       (coalesce(l.subject_type, '') || CASE WHEN l.subject_id IS NULL THEN '' ELSE ' ' || l.subject_id END)::text,
                       split_part(coalesce(l.exception, ''), E'\n', 1)::text
                FROM core.app_log l
                JOIN anchor a ON a.correlation_id = l.correlation_id
                LEFT JOIN core.users u ON u.id = l.user_id
                LEFT JOIN core.objects o ON o.id = l.object_id
                ORDER BY l.at, l.id;
            $$;
            """;

        private const string RecordsByDayBefore = """
            CREATE OR REPLACE FUNCTION reports.core_records_by_day(
                p_from date DEFAULT NULL,
                p_to date DEFAULT NULL,
                p_object_ids bigint[] DEFAULT NULL,
                p_user_ids bigint[] DEFAULT NULL)
            RETURNS TABLE (
                day date,
                module_code text,
                records integer,
                people integer,
                objects integer,
                problems integer)
            LANGUAGE sql
            STABLE
            SECURITY INVOKER
            AS $$
                SELECT (l.at AT TIME ZONE 'Europe/Kyiv')::date AS day,
                       l.module_code::text,
                       count(*) FILTER (WHERE l.level <= 1)::integer,
                       count(DISTINCT l.user_id)::integer,
                       count(DISTINCT l.object_id)::integer,
                       count(*) FILTER (WHERE l.level >= 3)::integer
                FROM core.app_log l
                WHERE l.event_code IS NOT NULL
                  AND (p_from IS NULL OR (l.at AT TIME ZONE 'Europe/Kyiv')::date >= p_from)
                  AND (p_to IS NULL OR (l.at AT TIME ZONE 'Europe/Kyiv')::date <= p_to)
                  AND (p_object_ids IS NULL OR l.object_id = ANY (p_object_ids))
                  AND (p_user_ids IS NULL OR l.user_id = ANY (p_user_ids))
                GROUP BY 1, 2
                ORDER BY 1 DESC, 2;
            $$;
            """;

        private const string EnsurePartitionsBefore = """
            CREATE OR REPLACE FUNCTION core.fn_app_log_ensure_partitions(days_ahead integer DEFAULT 7, from_day date DEFAULT current_date)
            RETURNS integer LANGUAGE plpgsql AS $body$
            DECLARE
                day     date;
                name    text;
                created integer := 0;
            BEGIN
                FOR day IN SELECT generate_series(from_day, from_day + days_ahead, interval '1 day')::date LOOP
                    name := 'app_log_' || to_char(day, 'YYYYMMDD');
                    IF NOT EXISTS (
                        SELECT 1 FROM pg_class c
                        JOIN pg_namespace n ON n.oid = c.relnamespace
                        WHERE n.nspname = 'core' AND c.relname = name)
                    THEN
                        EXECUTE format(
                            'CREATE TABLE %I.%I PARTITION OF %I.%I FOR VALUES FROM (%L) TO (%L)',
                            'core', name, 'core', 'app_log', day, day + 1);
                        created := created + 1;
                    END IF;
                END LOOP;
                RETURN created;
            END
            $body$;
            """;
    }
}
