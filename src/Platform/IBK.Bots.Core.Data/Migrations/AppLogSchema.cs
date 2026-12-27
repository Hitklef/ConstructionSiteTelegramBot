using Microsoft.EntityFrameworkCore.Migrations;

namespace IBK.Bots.Core.Data.Migrations;

/// <summary>
/// <c>core.app_log</c> (DB_SCHEMA §1.7, plan/06 §4): the one place the platform logs to. Written in raw SQL rather than
/// through the model, because it is a daily-partitioned, append-only technical table with no foreign keys: partitions
/// are created ahead by a job and dropped whole when they age out, which is what makes retention free instead of a
/// delete of millions of rows.
/// </summary>
public static class AppLogSchema
{
    public const string Table = "app_log";

    /// <summary>Ids are handed out in blocks (plan/06 §4): one round trip per <see cref="IdBlockSize"/> events.</summary>
    public const string IdSequence = "app_log_id_seq";

    /// <summary>How many ids one <c>nextval</c> reserves; a restart loses the rest of the block, which costs nothing.</summary>
    public const int IdBlockSize = 1000;

    public const string EnsurePartitionsFunction = "fn_app_log_ensure_partitions";

    public const string DropPartitionsFunction = "fn_app_log_drop_partitions";

    /// <summary>What a daily partition is called: the table name and the day (<c>app_log_20260917</c>).</summary>
    public const string PartitionNamePattern = "^" + Table + "_[0-9]{8}$";

    /// <summary>The partitioned table, its indexes, the id sequence and the default partition that catches anything unexpected.</summary>
    public static string CreateSql { get; } = $"""
        CREATE SEQUENCE IF NOT EXISTS {CoreDbContext.SchemaName}.{IdSequence} AS bigint INCREMENT BY {IdBlockSize} START WITH {IdBlockSize} CACHE 1;

        CREATE TABLE {CoreDbContext.SchemaName}.{Table} (
            id              bigint       NOT NULL DEFAULT nextval('{CoreDbContext.SchemaName}.{IdSequence}'),
            at              timestamptz  NOT NULL DEFAULT now(),
            level           smallint     NOT NULL,
            module_code     varchar(32),
            bot_id          bigint,
            event_code      varchar(64),
            message         text         NOT NULL,
            exception       text,
            correlation_id  uuid,
            tg_user_id      bigint,
            user_id         bigint,
            object_id       bigint,
            subject_type    varchar(32),
            subject_id      bigint,
            duration_ms     integer,
            properties      jsonb,
            CONSTRAINT pk_app_log PRIMARY KEY (id, at)
        ) PARTITION BY RANGE (at);

        CREATE INDEX ix_app_log_correlation_id ON {CoreDbContext.SchemaName}.{Table} (correlation_id) WHERE correlation_id IS NOT NULL;
        CREATE INDEX ix_app_log_level_at ON {CoreDbContext.SchemaName}.{Table} (level, at DESC);
        CREATE INDEX ix_app_log_module_code_at ON {CoreDbContext.SchemaName}.{Table} (module_code, at DESC);

        -- Nothing is ever lost because a partition was missing; the maintenance job keeps this one empty.
        CREATE TABLE {CoreDbContext.SchemaName}.{Table}_default PARTITION OF {CoreDbContext.SchemaName}.{Table} DEFAULT;
        """;

    /// <summary>
    /// Creates the daily partitions from today to <c>days_ahead</c> days later and reports how many it added. Identifiers
    /// are built with <c>format(%I)</c> from a date, so nothing a caller passes can become SQL (SECURITY §2).
    /// <para>
    /// Rows of a day that landed in the default partition — the process was stopped for longer than the week of
    /// partitions it keeps ahead, and its first lines after the restart were written before this ran — are moved
    /// into the day's partition as it is created: PostgreSQL refuses a partition whose range the default partition
    /// already holds rows of (23514), and until 2026-10-02 that refusal repeated every night, every log line stayed in
    /// the default partition and retention dropped nothing.
    /// </para>
    /// </summary>
    public static string EnsurePartitionsSql { get; } = $"""
        CREATE OR REPLACE FUNCTION {CoreDbContext.SchemaName}.{EnsurePartitionsFunction}(days_ahead integer DEFAULT 7, from_day date DEFAULT current_date)
        RETURNS integer LANGUAGE plpgsql AS $body$
        DECLARE
            day     date;
            name    text;
            created integer := 0;
            moved   bigint;
        BEGIN
            CREATE TEMP TABLE IF NOT EXISTS app_log_moving (LIKE {CoreDbContext.SchemaName}.{Table}) ON COMMIT DROP;
            FOR day IN SELECT generate_series(from_day, from_day + days_ahead, interval '1 day')::date LOOP
                name := '{Table}_' || to_char(day, 'YYYYMMDD');
                IF NOT EXISTS (
                    SELECT 1 FROM pg_class c
                    JOIN pg_namespace n ON n.oid = c.relnamespace
                    WHERE n.nspname = '{CoreDbContext.SchemaName}' AND c.relname = name)
                THEN
                    WITH taken AS (
                        DELETE FROM {CoreDbContext.SchemaName}.{Table}_default d
                        WHERE d.at >= day AND d.at < day + 1
                        RETURNING d.*)
                    INSERT INTO app_log_moving SELECT * FROM taken;
                    GET DIAGNOSTICS moved = ROW_COUNT;
                    EXECUTE format(
                        'CREATE TABLE %I.%I PARTITION OF %I.%I FOR VALUES FROM (%L) TO (%L)',
                        '{CoreDbContext.SchemaName}', name, '{CoreDbContext.SchemaName}', '{Table}', day, day + 1);
                    IF moved > 0 THEN
                        INSERT INTO {CoreDbContext.SchemaName}.{Table} SELECT * FROM app_log_moving;
                        TRUNCATE app_log_moving;
                    END IF;
                    created := created + 1;
                END IF;
            END LOOP;
            RETURN created;
        END
        $body$;
        """;

    /// <summary>
    /// Drops every daily partition that ends before <c>before</c> and returns their names. Retention is a DROP, not a
    /// DELETE: a day of logs disappears in milliseconds and takes its index pages with it.
    /// </summary>
    public static string DropPartitionsSql { get; } = $"""
        CREATE OR REPLACE FUNCTION {CoreDbContext.SchemaName}.{DropPartitionsFunction}(before date)
        RETURNS SETOF text LANGUAGE plpgsql AS $body$
        DECLARE
            part record;
        BEGIN
            FOR part IN
                SELECT c.relname AS name
                FROM pg_class c
                JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE n.nspname = '{CoreDbContext.SchemaName}'
                  AND c.relname ~ '{PartitionNamePattern}'
                  AND to_date(right(c.relname, 8), 'YYYYMMDD') < before
                ORDER BY c.relname
            LOOP
                EXECUTE format('DROP TABLE %I.%I', '{CoreDbContext.SchemaName}', part.name);
                RETURN NEXT part.name;
            END LOOP;
        END
        $body$;
        """;

    public static string DropSql { get; } = $"""
        DROP TABLE IF EXISTS {CoreDbContext.SchemaName}.{Table};
        DROP SEQUENCE IF EXISTS {CoreDbContext.SchemaName}.{IdSequence};
        DROP FUNCTION IF EXISTS {CoreDbContext.SchemaName}.{EnsurePartitionsFunction}(integer, date);
        DROP FUNCTION IF EXISTS {CoreDbContext.SchemaName}.{DropPartitionsFunction}(date);
        """;

    /// <summary>Migration helper: creates the table, the functions and the first week of partitions.</summary>
    public static MigrationBuilder CreateAppLog(this MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);

        migrationBuilder.Sql(CreateSql);
        migrationBuilder.Sql(EnsurePartitionsSql);
        migrationBuilder.Sql(DropPartitionsSql);
        migrationBuilder.Sql($"SELECT {CoreDbContext.SchemaName}.{EnsurePartitionsFunction}(7);");
        return migrationBuilder;
    }
}
