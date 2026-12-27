using System;
using System.Collections.Generic;
using System.Linq;
using IBK.Bots.Core.Data.Startup;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace IBK.Bots.Core.Data.Migrations
{
    /// <summary>
    /// <c>reports</c>, <c>report_parameters</c>, <c>report_runs</c> (DB_SCHEMA §1.8, plan/19 §5) and the two date
    /// helpers of the <c>first_record</c>/<c>last_record</c> defaults. The first two tables are the seeded catalogue:
    /// a report is a row, its questions are rows, and the engine reads nothing else. The third is history and cache
    /// in one — which is why it is the only one of the three the application may delete from, and why it is the only
    /// one without the delete guard.
    /// </summary>
    public partial class Reports : Migration
    {
        /// <summary>
        /// Every vocabulary and count this part introduces, kept where part 24 keeps the rest: in the database, so
        /// that a row the code could not produce cannot be produced by anything else either.
        /// </summary>
        private static IReadOnlyList<(string Table, string Name, string Check)> Checks { get; } =
        [
            ("reports", "ck_reports_row_limit", "row_limit > 0"),
            ("report_parameters", "ck_report_parameters_type",
                "type IN ('date', 'date_range', 'object_multi', 'foreman_multi', 'enum', 'bool', 'number', 'text', 'incident_code')"),
            ("report_parameters", "ck_report_parameters_default_rule",
                "default_rule IS NULL OR default_rule IN ('first_record', 'last_record', 'all', 'today', 'current_month')"),
            ("report_parameters", "ck_report_parameters_depends_on", "depends_on IS NULL OR depends_on <> code"),
            ("report_runs", "ck_report_runs_status", "status IN ('running', 'done', 'empty', 'failed', 'timeout')"),
            ("report_runs", "ck_report_runs_counts", "(duration_ms IS NULL OR duration_ms >= 0) AND (row_count IS NULL OR row_count >= 0)"),
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "reports",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    module_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    name_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    description_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    function_name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    allowed_roles = table.Column<string[]>(type: "text[]", nullable: false),
                    row_limit = table.Column<int>(type: "integer", nullable: false, defaultValue: 5000),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reports", x => x.id);
                    table.ForeignKey(
                        name: "fk_reports_modules_module_code",
                        column: x => x.module_code,
                        principalSchema: "core",
                        principalTable: "modules",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "report_parameters",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    report_id = table.Column<long>(type: "bigint", nullable: false),
                    code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    required = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    default_rule = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    hint_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    depends_on = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    options = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_report_parameters", x => x.id);
                    table.ForeignKey(
                        name: "fk_report_parameters_reports_report_id",
                        column: x => x.report_id,
                        principalSchema: "core",
                        principalTable: "reports",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "report_runs",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    report_id = table.Column<long>(type: "bigint", nullable: false),
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    @params = table.Column<string>(name: "params", type: "jsonb", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    duration_ms = table.Column<int>(type: "integer", nullable: true),
                    row_count = table.Column<int>(type: "integer", nullable: true),
                    truncated = table.Column<bool>(type: "boolean", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    pdf_file_id = table.Column<long>(type: "bigint", nullable: true),
                    xlsx_file_id = table.Column<long>(type: "bigint", nullable: true),
                    error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_report_runs", x => x.id);
                    table.ForeignKey(
                        name: "fk_report_runs_files_pdf_file_id",
                        column: x => x.pdf_file_id,
                        principalSchema: "core",
                        principalTable: "files",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_report_runs_files_xlsx_file_id",
                        column: x => x.xlsx_file_id,
                        principalSchema: "core",
                        principalTable: "files",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_report_runs_reports_report_id",
                        column: x => x.report_id,
                        principalSchema: "core",
                        principalTable: "reports",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_report_runs_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_report_parameters_report_id_code",
                schema: "core",
                table: "report_parameters",
                columns: new[] { "report_id", "code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_report_runs_pdf_file_id",
                schema: "core",
                table: "report_runs",
                column: "pdf_file_id");

            migrationBuilder.CreateIndex(
                name: "ix_report_runs_report_id_status_started_at",
                schema: "core",
                table: "report_runs",
                columns: new[] { "report_id", "status", "started_at" });

            migrationBuilder.CreateIndex(
                name: "ix_report_runs_user_id_report_id_started_at",
                schema: "core",
                table: "report_runs",
                columns: new[] { "user_id", "report_id", "started_at" });

            migrationBuilder.CreateIndex(
                name: "ix_report_runs_xlsx_file_id",
                schema: "core",
                table: "report_runs",
                column: "xlsx_file_id");

            migrationBuilder.CreateIndex(
                name: "ix_reports_code",
                schema: "core",
                table: "reports",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_reports_module_code_sort_order",
                schema: "core",
                table: "reports",
                columns: new[] { "module_code", "sort_order" });

            foreach ((string table, string name, string check) in Checks)
            {
                migrationBuilder.Sql($"ALTER TABLE {CoreDbContext.SchemaName}.{table} ADD CONSTRAINT {name} CHECK ({check});");
            }

            // A report definition is switched off, never removed (SECURITY §2). Its questions are not guarded: the
            // seeder drops a question the code stopped asking, the way it drops a module a bot stopped listing.
            migrationBuilder.ForbidDeleteOn(CoreDbContext.SchemaName, "reports");

            // The two helpers behind "від першого запису"; the schema is created by the grant maintenance, which
            // runs after the migrations on a fresh database, so this migration makes sure of it first.
            migrationBuilder.EnsureSchema(name: DatabaseGrants.ReportsSchema);
            foreach (string statement in ReportFunctions.All)
            {
                migrationBuilder.Sql(statement);
            }

            // The three service reports: the platform's own answers to "what happened?" (plan/19 §4).
            foreach (string statement in CoreReportFunctions.All)
            {
                migrationBuilder.Sql(statement);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (string statement in CoreReportFunctions.Dropped.Concat(ReportFunctions.Dropped))
            {
                migrationBuilder.Sql(statement);
            }

            migrationBuilder.DropTable(
                name: "report_parameters",
                schema: "core");

            migrationBuilder.DropTable(
                name: "report_runs",
                schema: "core");

            migrationBuilder.DropTable(
                name: "reports",
                schema: "core");
        }
    }
}
