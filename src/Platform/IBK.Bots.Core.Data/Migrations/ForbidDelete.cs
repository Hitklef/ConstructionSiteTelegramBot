using IBK.Bots.Core.Data.Startup;
using Microsoft.EntityFrameworkCore.Migrations;

namespace IBK.Bots.Core.Data.Migrations;

/// <summary>
/// <c>core.fn_forbid_delete()</c> (SECURITY §2, plan/04 §5): business tables never lose rows — "delete" is a status column.
/// The trigger is defence in depth behind the missing DELETE grant of <c>ibk_runtime</c>; even the owner (seeders, maintenance)
/// cannot delete from a guarded table. Every migration that creates a business table calls <see cref="ForbidDeleteOn"/>;
/// purge-only technical tables (DB_SCHEMA header) do not.
/// </summary>
public static class ForbidDelete
{
    /// <summary>SQLSTATE raised by the trigger; handlers and tests recognise a forbidden delete by it.</summary>
    public const string SqlState = "IBK01";

    public const string FunctionName = "fn_forbid_delete";

    /// <summary>Creates (or replaces) the trigger function in <c>core</c>; called by the first core migration.</summary>
    public static string CreateFunctionSql { get; } = $$"""
        CREATE OR REPLACE FUNCTION {{CoreDbContext.SchemaName}}.{{FunctionName}}() RETURNS trigger
        LANGUAGE plpgsql AS $body$
        BEGIN
            RAISE EXCEPTION 'DELETE is not allowed on %.%: rows of this table are never deleted, use its status column', TG_TABLE_SCHEMA, TG_TABLE_NAME
                USING ERRCODE = '{{SqlState}}';
        END
        $body$;
        """;

    /// <summary>Attaches the trigger to <paramref name="schema"/>.<paramref name="table"/> (idempotent).</summary>
    public static string AttachSql(string schema, string table)
    {
        DatabaseRoles.RequireIdentifier(schema);
        DatabaseRoles.RequireIdentifier(table);
        return $"CREATE OR REPLACE TRIGGER trg_{table}_forbid_delete BEFORE DELETE ON {schema}.{table} FOR EACH ROW EXECUTE FUNCTION {CoreDbContext.SchemaName}.{FunctionName}();";
    }

    /// <summary>Takes the trigger off <paramref name="schema"/>.<paramref name="table"/> — what a migration's <c>Down</c> runs.</summary>
    public static string DetachSql(string schema, string table)
    {
        DatabaseRoles.RequireIdentifier(schema);
        DatabaseRoles.RequireIdentifier(table);
        return $"DROP TRIGGER IF EXISTS trg_{table}_forbid_delete ON {schema}.{table};";
    }

    /// <summary>Migration helper: <c>migrationBuilder.ForbidDeleteOn("core", "bots")</c>.</summary>
    public static MigrationBuilder ForbidDeleteOn(this MigrationBuilder migrationBuilder, string schema, string table)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(AttachSql(schema, table));
        return migrationBuilder;
    }

    /// <summary>The reverse, for a migration's <c>Down</c>.</summary>
    public static MigrationBuilder AllowDeleteOn(this MigrationBuilder migrationBuilder, string schema, string table)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(DetachSql(schema, table));
        return migrationBuilder;
    }

    /// <summary>
    /// The SQL that puts the trigger on every table of <paramref name="schema"/> except the ones named — what a
    /// module's last migration step runs (part 24), so that a table added later without its own <c>ForbidDeleteOn</c>
    /// is still protected the moment the migration runs. Idempotent: <c>CREATE OR REPLACE TRIGGER</c>. Partitions
    /// inherit their parent's trigger and are skipped; the migrations history table is not a business table.
    /// </summary>
    public static string AttachToAllSql(string schema, IReadOnlyList<string> except)
    {
        DatabaseRoles.RequireIdentifier(schema);
        ArgumentNullException.ThrowIfNull(except);
        foreach (string table in except)
        {
            DatabaseRoles.RequireIdentifier(table);
        }

        string exceptions = except.Count == 0 ? "''" : string.Join(", ", except.Select(static table => $"'{table}'"));
        return $$"""
            DO $do$
            DECLARE t record;
            BEGIN
                FOR t IN
                    SELECT c.relname
                    FROM pg_class c
                    JOIN pg_namespace n ON n.oid = c.relnamespace
                    WHERE n.nspname = '{{schema}}'
                      AND c.relkind IN ('r', 'p')
                      AND c.relname NOT LIKE '\_\_%'
                      AND c.relname NOT IN ({{exceptions}})
                      AND NOT EXISTS (SELECT 1 FROM pg_inherits i WHERE i.inhrelid = c.oid)
                LOOP
                    EXECUTE format('CREATE OR REPLACE TRIGGER trg_%I_forbid_delete BEFORE DELETE ON %I.%I FOR EACH ROW EXECUTE FUNCTION {{CoreDbContext.SchemaName}}.{{FunctionName}}()', t.relname, '{{schema}}', t.relname);
                END LOOP;
            END
            $do$;
            """;
    }

    /// <summary>Puts the trigger on every table of the schema except the ones named (a module's <c>DeletableTables</c> and <c>UnprotectedTables</c>).</summary>
    public static MigrationBuilder ForbidDeleteOnAllTables(this MigrationBuilder migrationBuilder, string schema, IReadOnlyList<string> except)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(AttachToAllSql(schema, except));
        return migrationBuilder;
    }
}
