using System;
using IBK.Bots.Core.Data.Migrations;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace IBK.Bots.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class MasterData : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "counters",
                schema: "core",
                columns: table => new
                {
                    key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    value = table.Column<long>(type: "bigint", nullable: false, defaultValue: 0L),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_counters", x => x.key);
                    table.CheckConstraint("ck_counters_value", "value >= 0");
                });

            migrationBuilder.CreateTable(
                name: "roles",
                schema: "core",
                columns: table => new
                {
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name_key = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    is_system = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_roles", x => x.code);
                    table.CheckConstraint("ck_roles_code", "code ~ '^[a-z][a-z0-9_]*$'");
                });

            migrationBuilder.CreateTable(
                name: "users",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    full_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    phone = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    tg_user_id = table.Column<long>(type: "bigint", nullable: true),
                    tg_username = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    lang = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false, defaultValue: "uk"),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    bot_blocked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_by = table.Column<long>(type: "bigint", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    deactivated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    deactivated_by = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_users", x => x.id);
                    table.CheckConstraint("ck_users_lang", "lang IN ('uk', 'en', 'ru')");
                    table.CheckConstraint("ck_users_phone", "phone ~ '^\\+[1-9][0-9]{7,14}$'");
                    table.ForeignKey(
                        name: "fk_users_users_created_by",
                        column: x => x.created_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_users_users_deactivated_by",
                        column: x => x.deactivated_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "objects",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    code = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, defaultValue: "active"),
                    drive_folder_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    state = table.Column<string>(type: "jsonb", nullable: true),
                    request_seq = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    created_by = table.Column<long>(type: "bigint", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    archived_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    archived_by = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_objects", x => x.id);
                    table.CheckConstraint("ck_objects_code", "code ~ '^[A-Z0-9][A-Z0-9_-]*$'");
                    table.CheckConstraint("ck_objects_request_seq", "request_seq >= 0");
                    table.CheckConstraint("ck_objects_status", "status IN ('active', 'archived')");
                    table.ForeignKey(
                        name: "fk_objects_users_archived_by",
                        column: x => x.archived_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_objects_users_created_by",
                        column: x => x.created_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "settings",
                schema: "core",
                columns: table => new
                {
                    key = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    value = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    value_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    module_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    description_key = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    is_scoped = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    updated_by = table.Column<long>(type: "bigint", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_settings", x => x.key);
                    table.CheckConstraint("ck_settings_key", "key ~ '^[a-z][a-z0-9_.]*$'");
                    table.CheckConstraint("ck_settings_value_type", "value_type IN ('bool', 'int', 'decimal', 'time', 'text', 'json')");
                    table.ForeignKey(
                        name: "fk_settings_modules_module_code",
                        column: x => x.module_code,
                        principalSchema: "core",
                        principalTable: "modules",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_settings_users_updated_by",
                        column: x => x.updated_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "user_roles",
                schema: "core",
                columns: table => new
                {
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    role_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    granted_by = table.Column<long>(type: "bigint", nullable: true),
                    granted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_roles", x => new { x.user_id, x.role_code });
                    table.ForeignKey(
                        name: "fk_user_roles_roles_role_code",
                        column: x => x.role_code,
                        principalSchema: "core",
                        principalTable: "roles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_user_roles_users_granted_by",
                        column: x => x.granted_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_user_roles_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "audit_log",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    actor_user_id = table.Column<long>(type: "bigint", nullable: true),
                    actor_role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    module_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    action = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    entity = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    entity_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    object_id = table.Column<long>(type: "bigint", nullable: true),
                    details = table.Column<string>(type: "jsonb", nullable: true),
                    correlation_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_audit_log", x => x.id);
                    table.ForeignKey(
                        name: "fk_audit_log_objects_object_id",
                        column: x => x.object_id,
                        principalSchema: "core",
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_audit_log_users_actor_user_id",
                        column: x => x.actor_user_id,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "user_module_state",
                schema: "core",
                columns: table => new
                {
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    module_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    last_object_id = table.Column<long>(type: "bigint", nullable: true),
                    last_used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    state = table.Column<string>(type: "jsonb", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_module_state", x => new { x.user_id, x.module_code });
                    table.ForeignKey(
                        name: "fk_user_module_state_modules_module_code",
                        column: x => x.module_code,
                        principalSchema: "core",
                        principalTable: "modules",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_user_module_state_objects_last_object_id",
                        column: x => x.last_object_id,
                        principalSchema: "core",
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_user_module_state_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "user_objects",
                schema: "core",
                columns: table => new
                {
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    object_id = table.Column<long>(type: "bigint", nullable: false),
                    assigned_by = table.Column<long>(type: "bigint", nullable: true),
                    assigned_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_objects", x => new { x.user_id, x.object_id });
                    table.ForeignKey(
                        name: "fk_user_objects_objects_object_id",
                        column: x => x.object_id,
                        principalSchema: "core",
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_user_objects_users_assigned_by",
                        column: x => x.assigned_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_user_objects_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "setting_overrides",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    key = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    scope_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    scope_id = table.Column<long>(type: "bigint", nullable: false),
                    value = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    updated_by = table.Column<long>(type: "bigint", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_setting_overrides", x => x.id);
                    table.CheckConstraint("ck_setting_overrides_scope_type", "scope_type IN ('object', 'user')");
                    table.ForeignKey(
                        name: "fk_setting_overrides_settings_key",
                        column: x => x.key,
                        principalSchema: "core",
                        principalTable: "settings",
                        principalColumn: "key",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_setting_overrides_users_updated_by",
                        column: x => x.updated_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_audit_log_actor_user_id",
                schema: "core",
                table: "audit_log",
                column: "actor_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_audit_log_at",
                schema: "core",
                table: "audit_log",
                column: "at");

            migrationBuilder.CreateIndex(
                name: "ix_audit_log_correlation_id",
                schema: "core",
                table: "audit_log",
                column: "correlation_id");

            migrationBuilder.CreateIndex(
                name: "ix_audit_log_entity_entity_id",
                schema: "core",
                table: "audit_log",
                columns: new[] { "entity", "entity_id" });

            migrationBuilder.CreateIndex(
                name: "ix_audit_log_object_id",
                schema: "core",
                table: "audit_log",
                column: "object_id");

            migrationBuilder.CreateIndex(
                name: "ix_objects_archived_by",
                schema: "core",
                table: "objects",
                column: "archived_by");

            migrationBuilder.CreateIndex(
                name: "ix_objects_code",
                schema: "core",
                table: "objects",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_objects_created_by",
                schema: "core",
                table: "objects",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ix_objects_name",
                schema: "core",
                table: "objects",
                column: "name");

            migrationBuilder.CreateIndex(
                name: "ix_setting_overrides_key_scope_type_scope_id",
                schema: "core",
                table: "setting_overrides",
                columns: new[] { "key", "scope_type", "scope_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_setting_overrides_updated_by",
                schema: "core",
                table: "setting_overrides",
                column: "updated_by");

            migrationBuilder.CreateIndex(
                name: "ix_settings_module_code",
                schema: "core",
                table: "settings",
                column: "module_code");

            migrationBuilder.CreateIndex(
                name: "ix_settings_updated_by",
                schema: "core",
                table: "settings",
                column: "updated_by");

            migrationBuilder.CreateIndex(
                name: "ix_user_module_state_last_object_id",
                schema: "core",
                table: "user_module_state",
                column: "last_object_id");

            migrationBuilder.CreateIndex(
                name: "ix_user_module_state_module_code",
                schema: "core",
                table: "user_module_state",
                column: "module_code");

            migrationBuilder.CreateIndex(
                name: "ix_user_objects_assigned_by",
                schema: "core",
                table: "user_objects",
                column: "assigned_by");

            migrationBuilder.CreateIndex(
                name: "ix_user_objects_object_id",
                schema: "core",
                table: "user_objects",
                column: "object_id");

            migrationBuilder.CreateIndex(
                name: "ix_user_roles_granted_by",
                schema: "core",
                table: "user_roles",
                column: "granted_by");

            migrationBuilder.CreateIndex(
                name: "ix_user_roles_role_code",
                schema: "core",
                table: "user_roles",
                column: "role_code");

            migrationBuilder.CreateIndex(
                name: "ix_users_created_by",
                schema: "core",
                table: "users",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ix_users_deactivated_by",
                schema: "core",
                table: "users",
                column: "deactivated_by");

            migrationBuilder.CreateIndex(
                name: "ix_users_phone",
                schema: "core",
                table: "users",
                column: "phone",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_users_tg_user_id",
                schema: "core",
                table: "users",
                column: "tg_user_id",
                unique: true,
                filter: "tg_user_id IS NOT NULL");

            // No physical deletes of business data (SECURITY §2): people, objects, their links, the settings and the
            // audit trail are guarded by the trigger even against the owner role. Technical rows of later parts
            // (tg_updates, job_runs, notifications) are the exception and declare themselves purge-only.
            foreach (string table in new[] { "users", "roles", "user_roles", "objects", "settings", "setting_overrides", "audit_log" })
            {
                migrationBuilder.ForbidDeleteOn("core", table);
            }

            // The master-data and settings caches of every process reload on these notifications (plan/05 §5).
            migrationBuilder.Sql(NotifyTriggers.CreateFunctionsSql);
            foreach (string table in new[] { "users", "user_roles", "objects", "user_objects" })
            {
                migrationBuilder.NotifyMasterOn("core", table);
            }

            foreach (string table in new[] { "settings", "setting_overrides" })
            {
                migrationBuilder.NotifySettingsOn("core", table);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (string table in new[] { "users", "roles", "user_roles", "objects", "settings", "setting_overrides", "audit_log" })
            {
                migrationBuilder.AllowDeleteOn("core", table);
            }

            migrationBuilder.Sql(NotifyTriggers.DropFunctionsSql);

            migrationBuilder.DropTable(
                name: "audit_log",
                schema: "core");

            migrationBuilder.DropTable(
                name: "counters",
                schema: "core");

            migrationBuilder.DropTable(
                name: "setting_overrides",
                schema: "core");

            migrationBuilder.DropTable(
                name: "user_module_state",
                schema: "core");

            migrationBuilder.DropTable(
                name: "user_objects",
                schema: "core");

            migrationBuilder.DropTable(
                name: "user_roles",
                schema: "core");

            migrationBuilder.DropTable(
                name: "settings",
                schema: "core");

            migrationBuilder.DropTable(
                name: "objects",
                schema: "core");

            migrationBuilder.DropTable(
                name: "roles",
                schema: "core");

            migrationBuilder.DropTable(
                name: "users",
                schema: "core");
        }
    }
}
