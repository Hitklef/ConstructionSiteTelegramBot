using System;
using IBK.Bots.Core.Data.Migrations;
using IBK.Bots.Core.Data.Startup;
using IBK.Bots.Staffing.Infrastructure.Reports;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace IBK.Bots.Staffing.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Schema <c>staffing</c> (DB_SCHEMA §3, plan/14): two tables, one partial unique index — one current report per
    /// object and day — the vocabularies as CHECKs, the forbid-delete trigger on both tables, and the three report
    /// functions of plan/19 in schema <c>reports</c>.
    /// </summary>
    public partial class InitialStaffing : Migration
    {
        /// <summary>What the database refuses whatever the code does (SECURITY §2, part 24).</summary>
        internal static readonly (string Table, string Name, string Check)[] Checks =
        [
            ("reports", "ck_reports_status", "status IN ('current', 'superseded', 'cancelled')"),
            ("reports", "ck_reports_people_count", "people_count >= 1"),
            ("reports", "ck_reports_cancelled", "status <> 'cancelled' OR cancelled_at IS NOT NULL"),
            ("report_people", "ck_report_people_position", "position >= 1"),
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "staffing");

            migrationBuilder.CreateTable(
                name: "reports",
                schema: "staffing",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    object_id = table.Column<long>(type: "bigint", nullable: false),
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    work_date = table.Column<DateOnly>(type: "date", nullable: false),
                    submitted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    superseded_by = table.Column<long>(type: "bigint", nullable: true),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancelled_by = table.Column<long>(type: "bigint", nullable: true),
                    people_count = table.Column<int>(type: "integer", nullable: false),
                    source_bot_id = table.Column<long>(type: "bigint", nullable: true),
                    source_chat_id = table.Column<long>(type: "bigint", nullable: true),
                    source_message_id = table.Column<int>(type: "integer", nullable: true),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reports", x => x.id);
                    table.ForeignKey(
                        name: "fk_reports_objects_object_id",
                        column: x => x.object_id,
                        principalSchema: "core",
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reports_reports_superseded_by",
                        column: x => x.superseded_by,
                        principalSchema: "staffing",
                        principalTable: "reports",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reports_users_cancelled_by",
                        column: x => x.cancelled_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reports_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "report_people",
                schema: "staffing",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    report_id = table.Column<long>(type: "bigint", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    name_raw = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    name_normalized = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_report_people", x => x.id);
                    table.ForeignKey(
                        name: "fk_report_people_reports_report_id",
                        column: x => x.report_id,
                        principalSchema: "staffing",
                        principalTable: "reports",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_report_people_name_normalized",
                schema: "staffing",
                table: "report_people",
                column: "name_normalized");

            migrationBuilder.CreateIndex(
                name: "ix_report_people_report_id_position",
                schema: "staffing",
                table: "report_people",
                columns: new[] { "report_id", "position" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_reports_cancelled_by",
                schema: "staffing",
                table: "reports",
                column: "cancelled_by");

            migrationBuilder.CreateIndex(
                name: "ix_reports_object_id_work_date",
                schema: "staffing",
                table: "reports",
                columns: new[] { "object_id", "work_date" },
                unique: true,
                filter: "status = 'current'");

            migrationBuilder.CreateIndex(
                name: "ix_reports_object_id_work_date_status",
                schema: "staffing",
                table: "reports",
                columns: new[] { "object_id", "work_date", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_reports_superseded_by",
                schema: "staffing",
                table: "reports",
                column: "superseded_by");

            migrationBuilder.CreateIndex(
                name: "ix_reports_user_id_work_date",
                schema: "staffing",
                table: "reports",
                columns: new[] { "user_id", "work_date" });

            foreach ((string table, string name, string check) in Checks)
            {
                migrationBuilder.Sql($"ALTER TABLE {StaffingDbContext.Schema}.{table} ADD CONSTRAINT {name} CHECK ({check})");
            }

            // A timesheet is never deleted: a replaced one is the audit and a cancelled one is a statement (SECURITY §2).
            migrationBuilder.ForbidDeleteOnAllTables(StaffingDbContext.Schema, StaffingDbContext.DeletableTables);

            // The reports of plan/19 ship with the module that owns their data. The schema is created by the grant
            // maintenance, which runs after the migrations on a fresh database — so this migration makes sure of it.
            migrationBuilder.EnsureSchema(name: DatabaseGrants.ReportsSchema);
            foreach (string statement in StaffingReportFunctions.All)
            {
                migrationBuilder.Sql(statement);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (string statement in StaffingReportFunctions.Dropped)
            {
                migrationBuilder.Sql(statement);
            }

            migrationBuilder.DropTable(
                name: "report_people",
                schema: "staffing");

            migrationBuilder.DropTable(
                name: "reports",
                schema: "staffing");
        }
    }
}
