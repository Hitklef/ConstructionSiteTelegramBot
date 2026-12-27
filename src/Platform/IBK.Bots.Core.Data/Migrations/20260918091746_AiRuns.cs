using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace IBK.Bots.Core.Data.Migrations
{
    /// <summary>
    /// <c>ai_runs</c> (DB_SCHEMA §1.7, plan/11): the ledger of every model call — made, failed or refused for lack of
    /// budget. It is summed before each call and audited after each month, so it carries the delete guard: a cost
    /// that can be removed is not a cost.
    /// </summary>
    public partial class AiRuns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ai_runs",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    module_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    task_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    prompt_version = table.Column<int>(type: "integer", nullable: false),
                    runtime = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    model = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    input_tokens = table.Column<long>(type: "bigint", nullable: false),
                    output_tokens = table.Column<long>(type: "bigint", nullable: false),
                    cost_usd = table.Column<decimal>(type: "numeric(10,4)", nullable: false),
                    duration_ms = table.Column<long>(type: "bigint", nullable: false),
                    outcome = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    correlation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    subject_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    subject_id = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ai_runs", x => x.id);
                    table.ForeignKey(
                        name: "fk_ai_runs_modules_module_code",
                        column: x => x.module_code,
                        principalSchema: "core",
                        principalTable: "modules",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_ai_runs_module_code_at",
                schema: "core",
                table: "ai_runs",
                columns: new[] { "module_code", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_ai_runs_subject_type_subject_id",
                schema: "core",
                table: "ai_runs",
                columns: new[] { "subject_type", "subject_id" });

            migrationBuilder.Sql("""
                ALTER TABLE core.ai_runs ADD CONSTRAINT ck_ai_runs_outcome
                    CHECK (outcome IN ('ok', 'error', 'timeout', 'budget_exceeded'));
                """);
            migrationBuilder.ForbidDeleteOn("core", "ai_runs");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AllowDeleteOn("core", "ai_runs");
            migrationBuilder.DropTable(
                name: "ai_runs",
                schema: "core");
        }
    }
}
