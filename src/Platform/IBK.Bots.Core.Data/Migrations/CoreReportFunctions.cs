using System.Globalization;
using IBK.Bots.Core.Data.Startup;

namespace IBK.Bots.Core.Data.Migrations;

/// <summary>
/// The three service reports of plan/19 §4 — the ones about the platform itself rather than about any module's
/// business. They exist so that the engine is useful the day it is built, and so that an administrator can answer
/// "what happened?" without anybody opening a database.
/// <para>
/// <c>core.app_log.level</c> holds Serilog's numbering (<c>AppLogRow.StoredLevelOf</c>: Info 2, Notice 3, Error 4,
/// Critical 5), so a record is a line at Info or below and a problem one at Error or above; until 2026-10-02 the
/// functions compared against the platform's own <c>ErrorLevel</c> numbers and «Записи за днями» counted 0 records
/// for every day. An incident's chain is anchored on the record itself, so a record without a correlation id is
/// still shown.
/// </para>
/// <para>
/// All three read <c>core</c> and nothing else, which is the one rule that matters here: Core does not know where
/// a module keeps its records, and SQL that named <c>expenses.records</c> would make it know. What Core does have is
/// the log every module already writes to — every submission, every decision, every failure passes through it with
/// its module, its object and its person — and counting those is an honest answer to "скільки записів за день",
/// bounded by <c>log.retention_days</c> rather than by the modules' own history.
/// </para>
/// </summary>
public static class CoreReportFunctions
{
    public const string Schema = DatabaseGrants.ReportsSchema;

    public const string Incident = $"{Schema}.core_incident";

    public const string RecordsByDay = $"{Schema}.core_records_by_day";

    public const string Drafts = $"{Schema}.core_drafts";

    /// <summary>
    /// One incident code, and everything that happened under the same correlation id. It is the screen part 18 opens
    /// from 🔎 За кодом, and the reason an error message a foreman photographs is worth anything at all.
    /// <para>
    /// It takes the record's id rather than the code: the code's alphabet (plan/06 §4) is decoded by the engine,
    /// which already implements it, and an alphabet implemented twice is an alphabet that eventually disagrees.
    /// </para>
    /// </summary>
    public static string IncidentSql { get; } = $"""
        CREATE OR REPLACE FUNCTION {Incident}(p_id bigint)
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
                   CASE
                       WHEN l.level >= 5 THEN 'Critical' WHEN l.level = 4 THEN 'Error' WHEN l.level = 3 THEN 'Notice'
                       WHEN l.level = 2 THEN 'Info' ELSE 'Debug'
                   END::text,
                   l.module_code::text,
                   l.event_code::text,
                   l.message::text,
                   u.full_name::text,
                   o.name::text,
                   (coalesce(l.subject_type, '') || CASE WHEN l.subject_id IS NULL THEN '' ELSE ' ' || l.subject_id END)::text,
                   split_part(coalesce(l.exception, ''), E'\n', 1)::text
            FROM core.app_log l
            CROSS JOIN anchor a
            LEFT JOIN core.users u ON u.id = l.user_id
            LEFT JOIN core.objects o ON o.id = l.object_id
            WHERE l.id = p_id OR (a.correlation_id IS NOT NULL AND l.correlation_id = a.correlation_id)
            ORDER BY l.at, l.id;
        $$;
        """;

    /// <summary>
    /// What each module recorded, by day. The counts are of the events the modules raise themselves (plan/06 §4), so
    /// the report says what the platform saw rather than what any one schema holds — which is what lets it cover
    /// every module, including the ones that do not exist yet.
    /// </summary>
    public static string RecordsByDaySql { get; } = $"""
        CREATE OR REPLACE FUNCTION {RecordsByDay}(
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
                   count(*) FILTER (WHERE l.level <= 2)::integer,
                   count(DISTINCT l.user_id)::integer,
                   count(DISTINCT l.object_id)::integer,
                   count(*) FILTER (WHERE l.level >= 4)::integer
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

    /// <summary>
    /// Who is in the middle of something. A draft is the middle of a sentence and is deleted when the sentence ends
    /// (plan/08 §4), so this is deliberately about now rather than about history: the question it answers is "хто
    /// застряг", and that question is only ever asked about the present.
    /// </summary>
    public static string DraftsSql { get; } = $"""
        CREATE OR REPLACE FUNCTION {Drafts}(p_user_ids bigint[] DEFAULT NULL)
        RETURNS TABLE (
            person text,
            module_code text,
            flow_code text,
            step_code text,
            object_name text,
            started_at timestamptz,
            updated_at timestamptz,
            minutes integer,
            waiting boolean)
        LANGUAGE sql
        STABLE
        SECURITY INVOKER
        AS $$
            SELECT coalesce(u.full_name, '—')::text,
                   d.module_code::text,
                   d.flow_code::text,
                   d.step_code::text,
                   o.name::text,
                   d.started_at,
                   d.updated_at,
                   (extract(epoch FROM (now() - d.updated_at)) / 60)::integer,
                   d.pending_question IS NOT NULL
            FROM core.dialog_drafts d
            LEFT JOIN core.users u ON u.id = d.user_id
            LEFT JOIN core.objects o ON o.id = (d.draft ->> 'object_id')::bigint
            WHERE p_user_ids IS NULL OR d.user_id = ANY (p_user_ids)
            ORDER BY d.updated_at;
        $$;
        """;

    /// <summary>The labels and formats the engine renders these three with (DB_SCHEMA §5).</summary>
    public static string CommentsSql { get; } = string.Join(
        "\n",
        Comment($"{Incident}(bigint)", """
            {"at":{"label":"Коли","format":"datetime"},"level":{"label":"Рівень"},
             "module_code":{"label":"Модуль"},"event_code":{"label":"Подія"},
             "message":{"label":"Повідомлення"},"person":{"label":"Хто"},
             "object_name":{"label":"Об'єкт"},"subject":{"label":"Запис"},
             "exception":{"label":"Помилка"}}
            """),
        Comment($"{RecordsByDay}(date, date, bigint[], bigint[])", """
            {"day":{"label":"День","format":"date"},"module_code":{"label":"Модуль"},
             "records":{"label":"Записів","format":"number"},"people":{"label":"Людей","format":"number"},
             "objects":{"label":"Об'єктів","format":"number"},"problems":{"label":"Проблем","format":"number"}}
            """),
        Comment($"{Drafts}(bigint[])", """
            {"person":{"label":"Хто"},"module_code":{"label":"Модуль"},"flow_code":{"label":"Сценарій"},
             "step_code":{"label":"Крок"},"object_name":{"label":"Об'єкт"},
             "started_at":{"label":"Почав","format":"datetime"},"updated_at":{"label":"Останній крок","format":"datetime"},
             "minutes":{"label":"Хвилин тому","format":"number"},"waiting":{"label":"Чекає відповіді"}}
            """));

    public static IReadOnlyList<string> All { get; } = [IncidentSql, RecordsByDaySql, DraftsSql, CommentsSql];

    public static IReadOnlyList<string> Dropped { get; } =
    [
        $"DROP FUNCTION IF EXISTS {Incident}(bigint);",
        $"DROP FUNCTION IF EXISTS {RecordsByDay}(date, date, bigint[], bigint[]);",
        $"DROP FUNCTION IF EXISTS {Drafts}(bigint[]);",
    ];

    private static string Comment(string signature, string labels) =>
        string.Create(CultureInfo.InvariantCulture, $"COMMENT ON FUNCTION {signature} IS '{Compact(labels)}';");

    /// <summary>The JSON as one line, with the quotes a SQL literal needs doubled.</summary>
    private static string Compact(string labels) =>
        string.Join(' ', labels.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Replace("'", "''", StringComparison.Ordinal);
}
