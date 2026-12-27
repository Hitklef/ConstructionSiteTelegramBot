using System;
using IBK.Bots.Core.Data.Migrations;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace IBK.Bots.Expenses.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Schema <c>expenses</c> (DB_SCHEMA §2, part 13): what a foreman sent, what was written from it, and the duplicate
    /// guard's memory. Every vocabulary and count carries a CHECK (SECURITY §2, part 24's discipline), and the
    /// business tables carry the forbid-delete trigger — the one table the application may delete from is the index.
    /// </summary>
    public partial class InitialExpenses : Migration
    {
        /// <summary>The CHECKs of this schema: what a status column may say, what a number may be.</summary>
        internal static readonly (string Table, string Name, string Check)[] Checks =
        [
            ("submissions", "ck_submissions_kind", "kind IN ('text', 'photo')"),
            ("submissions", "ck_submissions_status", "status IN ('received', 'processing', 'needs_confirmation', 'written', 'cancelled', 'failed', 'unrecognized')"),
            ("submissions", "ck_submissions_message", "message_id >= 0"),
            ("records", "ck_records_status", "status IN ('written', 'cancelled')"),
            ("records", "ck_records_source_kind", "source_kind IN ('text', 'photo')"),
            ("records", "ck_records_amount", "amount_kop >= 0 AND (unit_price_kop IS NULL OR unit_price_kop >= 0) AND (qty IS NULL OR qty > 0)"),
            ("records", "ck_records_confidence", "confidence >= 0 AND confidence <= 1"),
            ("records", "ck_records_cancelled", "status <> 'cancelled' OR cancelled_at IS NOT NULL"),
            ("receipt_index", "ck_receipt_index_amount", "amount_kop >= 0"),
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "expenses");

            migrationBuilder.CreateTable(
                name: "submissions",
                schema: "expenses",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    bot_id = table.Column<long>(type: "bigint", nullable: false),
                    chat_id = table.Column<long>(type: "bigint", nullable: false),
                    message_id = table.Column<long>(type: "bigint", nullable: false),
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    object_id = table.Column<long>(type: "bigint", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    raw_text = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    tg_file_id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    tg_file_unique_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    file_id = table.Column<long>(type: "bigint", nullable: true),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ai_run_id = table.Column<long>(type: "bigint", nullable: true),
                    ocr_summary = table.Column<string>(type: "jsonb", nullable: true),
                    prepared = table.Column<string>(type: "jsonb", nullable: true),
                    failure_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    card_message_id = table.Column<int>(type: "integer", nullable: true),
                    received_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    finished_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    correlation_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_submissions", x => x.id);
                    table.ForeignKey(
                        name: "fk_submissions_ai_runs_ai_run_id",
                        column: x => x.ai_run_id,
                        principalSchema: "core",
                        principalTable: "ai_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_submissions_files_file_id",
                        column: x => x.file_id,
                        principalSchema: "core",
                        principalTable: "files",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_submissions_objects_object_id",
                        column: x => x.object_id,
                        principalSchema: "core",
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_submissions_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "records",
                schema: "expenses",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    submission_id = table.Column<long>(type: "bigint", nullable: false),
                    object_id = table.Column<long>(type: "bigint", nullable: false),
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    expense_date = table.Column<DateOnly>(type: "date", nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    amount_kop = table.Column<long>(type: "bigint", nullable: false),
                    currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: false, defaultValue: "UAH"),
                    qty = table.Column<decimal>(type: "numeric(14,3)", nullable: true),
                    unit = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    unit_price_kop = table.Column<long>(type: "bigint", nullable: true),
                    vendor = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    comment = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    confidence = table.Column<decimal>(type: "numeric(4,3)", nullable: false),
                    source_kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    written_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancelled_by = table.Column<long>(type: "bigint", nullable: true),
                    cancel_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_records", x => x.id);
                    table.ForeignKey(
                        name: "fk_records_objects_object_id",
                        column: x => x.object_id,
                        principalSchema: "core",
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_records_submissions_submission_id",
                        column: x => x.submission_id,
                        principalSchema: "expenses",
                        principalTable: "submissions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_records_users_cancelled_by",
                        column: x => x.cancelled_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_records_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "receipt_index",
                schema: "expenses",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    object_id = table.Column<long>(type: "bigint", nullable: false),
                    vendor_normalized = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    amount_kop = table.Column<long>(type: "bigint", nullable: false),
                    expense_date = table.Column<DateOnly>(type: "date", nullable: false),
                    tg_file_unique_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    record_id = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_receipt_index", x => x.id);
                    table.ForeignKey(
                        name: "fk_receipt_index_objects_object_id",
                        column: x => x.object_id,
                        principalSchema: "core",
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_receipt_index_records_record_id",
                        column: x => x.record_id,
                        principalSchema: "expenses",
                        principalTable: "records",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_receipt_index_created_at",
                schema: "expenses",
                table: "receipt_index",
                column: "created_at");

            migrationBuilder.CreateIndex(
                name: "ix_receipt_index_object_id_expense_date_amount_kop",
                schema: "expenses",
                table: "receipt_index",
                columns: new[] { "object_id", "expense_date", "amount_kop" });

            migrationBuilder.CreateIndex(
                name: "ix_receipt_index_record_id",
                schema: "expenses",
                table: "receipt_index",
                column: "record_id");

            migrationBuilder.CreateIndex(
                name: "ix_receipt_index_tg_file_unique_id",
                schema: "expenses",
                table: "receipt_index",
                column: "tg_file_unique_id");

            migrationBuilder.CreateIndex(
                name: "ix_records_cancelled_by",
                schema: "expenses",
                table: "records",
                column: "cancelled_by");

            migrationBuilder.CreateIndex(
                name: "ix_records_object_id_expense_date",
                schema: "expenses",
                table: "records",
                columns: new[] { "object_id", "expense_date" });

            migrationBuilder.CreateIndex(
                name: "ix_records_submission_id",
                schema: "expenses",
                table: "records",
                column: "submission_id");

            migrationBuilder.CreateIndex(
                name: "ix_records_user_id_written_at",
                schema: "expenses",
                table: "records",
                columns: new[] { "user_id", "written_at" });

            migrationBuilder.CreateIndex(
                name: "ix_submissions_ai_run_id",
                schema: "expenses",
                table: "submissions",
                column: "ai_run_id");

            migrationBuilder.CreateIndex(
                name: "ix_submissions_bot_id_chat_id_message_id",
                schema: "expenses",
                table: "submissions",
                columns: new[] { "bot_id", "chat_id", "message_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_submissions_file_id",
                schema: "expenses",
                table: "submissions",
                column: "file_id");

            migrationBuilder.CreateIndex(
                name: "ix_submissions_object_id",
                schema: "expenses",
                table: "submissions",
                column: "object_id");

            migrationBuilder.CreateIndex(
                name: "ix_submissions_status_received_at",
                schema: "expenses",
                table: "submissions",
                columns: new[] { "status", "received_at" });

            migrationBuilder.CreateIndex(
                name: "ix_submissions_user_id_received_at",
                schema: "expenses",
                table: "submissions",
                columns: new[] { "user_id", "received_at" });

            foreach ((string table, string name, string check) in Checks)
            {
                migrationBuilder.Sql($"ALTER TABLE expenses.{table} ADD CONSTRAINT {name} CHECK ({check})");
            }

            // No row of this schema is ever deleted by the application, except the duplicate guard's, which it purges.
            migrationBuilder.ForbidDeleteOnAllTables(ExpensesDbContext.Schema, ExpensesDbContext.DeletableTables);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "receipt_index",
                schema: "expenses");

            migrationBuilder.DropTable(
                name: "records",
                schema: "expenses");

            migrationBuilder.DropTable(
                name: "submissions",
                schema: "expenses");
        }
    }
}
