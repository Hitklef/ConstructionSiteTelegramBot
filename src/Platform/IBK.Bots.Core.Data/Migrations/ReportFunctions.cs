using IBK.Bots.Core.Data.Startup;

namespace IBK.Bots.Core.Data.Migrations;

/// <summary>
/// The two helper functions behind the <c>first_record</c> and <c>last_record</c> defaults of plan/19 §4. The wizard
/// asks them what "від першого запису" is before it asks the person anything, so the date it offers is the real span
/// of the data and not a guess.
/// <para>
/// A report says where its days live (<c>ReportDateSource</c>) and the helper reads that one column; a report that
/// says nothing gets the day this installation began, which is a correct lower bound for every business record there
/// can be — nothing is recorded before the first person exists. The three identifiers are quoted with <c>%I</c> and
/// checked against the catalogue first, so the dynamic statement cannot be anything but a <c>min</c> or a <c>max</c>
/// of one column; and the whole thing runs <c>SECURITY INVOKER</c>, which means under <c>ibk_reports_ro</c> — a role
/// that cannot write whatever it is asked to do.
/// </para>
/// </summary>
public static class ReportFunctions
{
    public const string Schema = DatabaseGrants.ReportsSchema;

    public const string FirstRecordDate = $"{Schema}.first_record_date";

    public const string LastRecordDate = $"{Schema}.last_record_date";

    /// <summary>Today in Kyiv as the database reckons it — the server's clock, which no harness can pin.</summary>
    public const string TodayKyiv = $"{Schema}.today_kyiv";

    /// <summary>The signature both are called with, for <c>COMMENT</c> and <c>DROP</c>.</summary>
    public const string Signature = "(text, text, text)";

    public static string CreateSql { get; } = $$"""
        CREATE OR REPLACE FUNCTION {{FirstRecordDate}}(p_schema text DEFAULT NULL, p_table text DEFAULT NULL, p_column text DEFAULT NULL)
        RETURNS date
        LANGUAGE plpgsql
        STABLE
        SECURITY INVOKER
        AS $body$
        DECLARE
            result date;
        BEGIN
            IF p_schema IS NULL OR p_table IS NULL OR p_column IS NULL THEN
                RETURN {{Schema}}.installation_start_date();
            END IF;

            IF NOT EXISTS (
                SELECT 1 FROM information_schema.columns
                WHERE table_schema = p_schema AND table_name = p_table AND column_name = p_column)
            THEN
                RETURN {{Schema}}.installation_start_date();
            END IF;

            EXECUTE format('SELECT min(%I)::date FROM %I.%I', p_column, p_schema, p_table) INTO result;
            RETURN coalesce(result, {{Schema}}.installation_start_date());
        END
        $body$;

        CREATE OR REPLACE FUNCTION {{LastRecordDate}}(p_schema text DEFAULT NULL, p_table text DEFAULT NULL, p_column text DEFAULT NULL)
        RETURNS date
        LANGUAGE plpgsql
        STABLE
        SECURITY INVOKER
        AS $body$
        DECLARE
            result date;
        BEGIN
            IF p_schema IS NULL OR p_table IS NULL OR p_column IS NULL THEN
                RETURN {{TodayKyiv}}();
            END IF;

            IF NOT EXISTS (
                SELECT 1 FROM information_schema.columns
                WHERE table_schema = p_schema AND table_name = p_table AND column_name = p_column)
            THEN
                RETURN {{TodayKyiv}}();
            END IF;

            EXECUTE format('SELECT max(%I)::date FROM %I.%I', p_column, p_schema, p_table) INTO result;
            RETURN coalesce(result, {{TodayKyiv}}());
        END
        $body$;
        """;

    /// <summary>
    /// The two dull answers the helpers fall back to. "Today" is the business day in Kyiv and not the server's, for
    /// the same reason every other date in this system is (plan/05 §4); the installation's first day is the earliest
    /// <c>created_at</c> of a person or an object, because nothing is recorded before somebody exists to record it.
    /// </summary>
    public static string CreateFallbacksSql { get; } = $"""
        CREATE OR REPLACE FUNCTION {TodayKyiv}()
        RETURNS date
        LANGUAGE sql
        STABLE
        SECURITY INVOKER
        AS $body$
            SELECT (now() AT TIME ZONE 'Europe/Kyiv')::date;
        $body$;

        CREATE OR REPLACE FUNCTION {Schema}.installation_start_date()
        RETURNS date
        LANGUAGE sql
        STABLE
        SECURITY INVOKER
        AS $body$
            SELECT coalesce(
                least(
                    (SELECT min(created_at) FROM {CoreDbContext.SchemaName}.users),
                    (SELECT min(created_at) FROM {CoreDbContext.SchemaName}.objects))
                    AT TIME ZONE 'Europe/Kyiv',
                now() AT TIME ZONE 'Europe/Kyiv')::date;
        $body$;
        """;

    /// <summary>What the labels of the two helpers say, for an administrator reading the catalogue.</summary>
    public static string CommentsSql { get; } = $"""
        COMMENT ON FUNCTION {FirstRecordDate}{Signature} IS 'plan/19: the day of the earliest record of the named column, or the day this installation began.';
        COMMENT ON FUNCTION {LastRecordDate}{Signature} IS 'plan/19: the day of the latest record of the named column, or today in Kyiv.';
        """;

    public static IReadOnlyList<string> All { get; } = [CreateFallbacksSql, CreateSql, CommentsSql];

    public static IReadOnlyList<string> Dropped { get; } =
    [
        $"DROP FUNCTION IF EXISTS {FirstRecordDate}{Signature};",
        $"DROP FUNCTION IF EXISTS {LastRecordDate}{Signature};",
        $"DROP FUNCTION IF EXISTS {Schema}.installation_start_date();",
        $"DROP FUNCTION IF EXISTS {TodayKyiv}();",
    ];
}
