using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace IBK.Bots.Core.Data.Migrations
{
    /// <summary>
    /// The scheduler and the reminders (plan/10 §4, DB_SCHEMA §1.6). Four tables, and two of them carry the whole
    /// design of this part in an index each: <c>scheduled_jobs.dedupe_key</c>, which is what makes "enqueue this
    /// once" true across containers and retries, and the unique index on <c>reminder_deliveries</c> below, which is
    /// what makes "one reminder per rule per day per person" true without anybody holding a lock.
    /// <para>
    /// <c>reminder_rules</c> is a business table and gets the delete guard: a rule that stopped sending is something
    /// somebody will ask about (SECURITY §2), so "delete" is its status column. The other three are technical — they
    /// are purged, and the point of them is that old rows go away.
    /// </para>
    /// </summary>
    public partial class Jobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "reminder_rules",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    module_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    kind = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    scope_type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    scope_id = table.Column<long>(type: "bigint", nullable: false),
                    time_local = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    days_of_week = table.Column<int[]>(type: "integer[]", nullable: false),
                    only_if_missing = table.Column<bool>(type: "boolean", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_by = table.Column<long>(type: "bigint", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reminder_rules", x => x.id);
                    table.ForeignKey(
                        name: "fk_reminder_rules_modules_module_code",
                        column: x => x.module_code,
                        principalSchema: "core",
                        principalTable: "modules",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "scheduled_jobs",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    module_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    kind = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    payload = table.Column<string>(type: "jsonb", nullable: true),
                    due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    cron = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    max_attempts = table.Column<int>(type: "integer", nullable: false, defaultValue: 5),
                    locked_by = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    locked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    dedupe_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    correlation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_scheduled_jobs", x => x.id);
                    table.ForeignKey(
                        name: "fk_scheduled_jobs_modules_module_code",
                        column: x => x.module_code,
                        principalSchema: "core",
                        principalTable: "modules",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "reminder_deliveries",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    rule_id = table.Column<long>(type: "bigint", nullable: false),
                    for_date = table.Column<DateOnly>(type: "date", nullable: false),
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    object_id = table.Column<long>(type: "bigint", nullable: true),
                    sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    notification_id = table.Column<long>(type: "bigint", nullable: true),
                    outcome = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reminder_deliveries", x => x.id);
                    table.ForeignKey(
                        name: "fk_reminder_deliveries_notifications_notification_id",
                        column: x => x.notification_id,
                        principalSchema: "core",
                        principalTable: "notifications",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reminder_deliveries_objects_object_id",
                        column: x => x.object_id,
                        principalSchema: "core",
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reminder_deliveries_reminder_rules_rule_id",
                        column: x => x.rule_id,
                        principalSchema: "core",
                        principalTable: "reminder_rules",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reminder_deliveries_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "job_runs",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    job_id = table.Column<long>(type: "bigint", nullable: false),
                    attempt = table.Column<int>(type: "integer", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    outcome = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    duration_ms = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_job_runs", x => x.id);
                    table.ForeignKey(
                        name: "fk_job_runs_scheduled_jobs_job_id",
                        column: x => x.job_id,
                        principalSchema: "core",
                        principalTable: "scheduled_jobs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_job_runs_job_id_started_at",
                schema: "core",
                table: "job_runs",
                columns: new[] { "job_id", "started_at" });

            migrationBuilder.CreateIndex(
                name: "ix_job_runs_started_at",
                schema: "core",
                table: "job_runs",
                column: "started_at");

            migrationBuilder.CreateIndex(
                name: "ix_reminder_deliveries_notification_id",
                schema: "core",
                table: "reminder_deliveries",
                column: "notification_id");

            migrationBuilder.CreateIndex(
                name: "ix_reminder_deliveries_object_id",
                schema: "core",
                table: "reminder_deliveries",
                column: "object_id");

            migrationBuilder.CreateIndex(
                name: "ix_reminder_deliveries_rule_id_for_date",
                schema: "core",
                table: "reminder_deliveries",
                columns: new[] { "rule_id", "for_date" });

            migrationBuilder.CreateIndex(
                name: "ix_reminder_deliveries_user_id",
                schema: "core",
                table: "reminder_deliveries",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_reminder_rules_module_code",
                schema: "core",
                table: "reminder_rules",
                column: "module_code");

            migrationBuilder.CreateIndex(
                name: "ix_reminder_rules_status_module_code",
                schema: "core",
                table: "reminder_rules",
                columns: new[] { "status", "module_code" });

            migrationBuilder.CreateIndex(
                name: "ix_scheduled_jobs_dedupe_key",
                schema: "core",
                table: "scheduled_jobs",
                column: "dedupe_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_scheduled_jobs_kind",
                schema: "core",
                table: "scheduled_jobs",
                column: "kind");

            migrationBuilder.CreateIndex(
                name: "ix_scheduled_jobs_module_code",
                schema: "core",
                table: "scheduled_jobs",
                column: "module_code");

            migrationBuilder.CreateIndex(
                name: "ix_scheduled_jobs_status_due_at",
                schema: "core",
                table: "scheduled_jobs",
                columns: new[] { "status", "due_at" });

            // EF cannot express this one: PostgreSQL treats two NULLs as different, so a rule on a person — which has
            // no object — would let the same person be claimed twice a day. Folding the object through coalesce is
            // what makes the index cover both kinds of rule with one rule of its own.
            migrationBuilder.Sql("""
                CREATE UNIQUE INDEX ux_reminder_deliveries_rule_date_user_object
                ON core.reminder_deliveries (rule_id, for_date, user_id, coalesce(object_id, 0));
                """);

            migrationBuilder.ForbidDeleteOn("core", "reminder_rules");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AllowDeleteOn("core", "reminder_rules");

            migrationBuilder.DropTable(
                name: "job_runs",
                schema: "core");

            migrationBuilder.DropTable(
                name: "reminder_deliveries",
                schema: "core");

            migrationBuilder.DropTable(
                name: "scheduled_jobs",
                schema: "core");

            migrationBuilder.DropTable(
                name: "reminder_rules",
                schema: "core");
        }
    }
}
