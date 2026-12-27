using IBK.Bots.Core.Data.Startup;
using Microsoft.EntityFrameworkCore.Migrations;

namespace IBK.Bots.Core.Data.Migrations;

/// <summary>
/// The two notification channels of the master-data caches (plan/05 §5): PostgreSQL tells every process that people,
/// objects or settings changed, and each one reloads its snapshot — that is how a change made in one container is
/// visible in the others within ~200 ms without polling. The payload is the table name, so a listener can log what
/// moved; the reload itself is always complete.
/// </summary>
public static class NotifyTriggers
{
    /// <summary>Channel for users, roles, user_roles, objects, user_objects.</summary>
    public const string MasterChannel = "master_changed";

    /// <summary>Channel for settings and setting_overrides.</summary>
    public const string SettingsChannel = "settings_changed";

    public static string CreateFunctionsSql { get; } = $$"""
        CREATE OR REPLACE FUNCTION {{CoreDbContext.SchemaName}}.fn_notify_master() RETURNS trigger
        LANGUAGE plpgsql AS $body$
        BEGIN
            PERFORM pg_notify('{{MasterChannel}}', TG_TABLE_NAME);
            RETURN NULL;
        END
        $body$;

        CREATE OR REPLACE FUNCTION {{CoreDbContext.SchemaName}}.fn_notify_settings() RETURNS trigger
        LANGUAGE plpgsql AS $body$
        BEGIN
            PERFORM pg_notify('{{SettingsChannel}}', TG_TABLE_NAME);
            RETURN NULL;
        END
        $body$;
        """;

    public static string DropFunctionsSql { get; } = $"""
        DROP FUNCTION IF EXISTS {CoreDbContext.SchemaName}.fn_notify_master();
        DROP FUNCTION IF EXISTS {CoreDbContext.SchemaName}.fn_notify_settings();
        """;

    /// <summary>Statement-level trigger after every write of the table; one notification per statement, not per row.</summary>
    public static string AttachSql(string schema, string table, string function)
    {
        DatabaseRoles.RequireIdentifier(schema);
        DatabaseRoles.RequireIdentifier(table);
        DatabaseRoles.RequireIdentifier(function);
        return $"CREATE OR REPLACE TRIGGER trg_{table}_notify AFTER INSERT OR UPDATE OR DELETE OR TRUNCATE ON {schema}.{table} " +
               $"FOR EACH STATEMENT EXECUTE FUNCTION {CoreDbContext.SchemaName}.{function}();";
    }

    public static MigrationBuilder NotifyMasterOn(this MigrationBuilder migrationBuilder, string schema, string table)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(AttachSql(schema, table, "fn_notify_master"));
        return migrationBuilder;
    }

    public static MigrationBuilder NotifySettingsOn(this MigrationBuilder migrationBuilder, string schema, string table)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql(AttachSql(schema, table, "fn_notify_settings"));
        return migrationBuilder;
    }
}
