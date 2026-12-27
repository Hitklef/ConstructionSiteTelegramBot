using System;
using IBK.Bots.Core.Data.Migrations;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace IBK.Bots.Materials.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// The delivery half of schema <c>materials</c> (DB_SCHEMA §4, plan/16): the documents that arrive, their
    /// lines and what each one turned out to be, the analogues both sides agreed to, what this supplier's wording
    /// has meant before, and what the matcher could not settle. It also replaces <c>v_request_items</c>, which from
    /// here on reads <c>qty_delivered</c> off the posted lines — so a request position becomes partly and then
    /// fully delivered by itself, without anybody setting a status anywhere.
    /// </summary>
    public partial class Deliveries : Migration
    {
        /// <summary>
        /// <c>v_request_items</c> exactly as this migration made it: counting posted deliveries. A migration is a
        /// snapshot of one moment, so it carries its own SQL — until 2026-10-07 it read <c>MaterialsViews</c>, and the
        /// closing columns a later migration adds would have been asked for before they existed.
        /// </summary>
        private const string DeliveredItemsSql = """
        CREATE OR REPLACE VIEW materials.v_request_items AS
        SELECT i.id,
               i.request_id,
               r.public_id,
               i.object_id,
               i.line_no,
               i.resource_item_id,
               i.pos_no,
               i.name,
               i.unit,
               i.qty_ordered,
               coalesce((SELECT sum(d.qty)
                         FROM materials.delivery_items d
                         WHERE d.request_item_id = i.id AND d.status = 'posted'), 0)::numeric(18,3) AS qty_delivered,
               i.off_sheet,
               i.over_plan,
               i.approved_at,
               i.approved_by,
               i.rejected_at,
               i.rejected_by,
               i.reject_comment,
               i.ordered_at,
               i.ordered_by,
               i.expected_date,
               i.cancelled_at,
               i.cancelled_by,
               r.created_by,
               r.created_at,
               CASE
                   WHEN i.rejected_at IS NOT NULL THEN 'rejected'
                   WHEN i.cancelled_at IS NOT NULL THEN 'cancelled'
                   WHEN coalesce((SELECT sum(d.qty) FROM materials.delivery_items d
                                  WHERE d.request_item_id = i.id AND d.status = 'posted'), 0) >= i.qty_ordered THEN 'done'
                   WHEN coalesce((SELECT sum(d.qty) FROM materials.delivery_items d
                                  WHERE d.request_item_id = i.id AND d.status = 'posted'), 0) > 0 THEN 'partial'
                   WHEN i.ordered_at IS NOT NULL THEN 'ordered'
                   WHEN i.approved_at IS NOT NULL THEN 'approved'
                   ELSE 'new'
               END AS status
        FROM materials.request_items i
        JOIN materials.requests r ON r.id = i.request_id
        """;

        /// <summary>What the database refuses whatever the code does (SECURITY §2, part 24).</summary>
        internal static readonly (string Table, string Name, string Check)[] Checks =
        [
            ("deliveries", "ck_deliveries_status", "status IN ('recognizing', 'awaiting_foreman', 'awaiting_office', 'posted', 'rejected', 'unreadable')"),
            ("deliveries", "ck_deliveries_source", "source IN ('invoice_ai', 'foreman_words', 'office_manual')"),
            ("deliveries", "ck_deliveries_total", "total_doc_kop IS NULL OR total_doc_kop >= 0"),
            // Neither side may refuse a document without saying why, and a posted one has a time and an actor.
            ("deliveries", "ck_deliveries_rejected", "status <> 'rejected' OR reject_reason IS NOT NULL"),
            ("deliveries", "ck_deliveries_posted", "status <> 'posted' OR (posted_at IS NOT NULL AND posted_by IS NOT NULL)"),
            ("delivery_items", "ck_delivery_items_line_no", "line_no >= 1"),
            ("delivery_items", "ck_delivery_items_qty", "qty > 0"),
            ("delivery_items", "ck_delivery_items_price", "price_kop IS NULL OR price_kop >= 0"),
            ("delivery_items", "ck_delivery_items_sum", "sum_kop IS NULL OR sum_kop >= 0"),
            ("delivery_items", "ck_delivery_items_status", "status IN ('pending', 'posted', 'question', 'rejected')"),
            ("delivery_items", "ck_delivery_items_match_kind", "match_kind IN ('exact', 'dictionary', 'model', 'substitution', 'manual', 'unmatched')"),
            ("delivery_items", "ck_delivery_items_confidence", "match_confidence >= 0 AND match_confidence <= 1"),
            // A line counted against nothing cannot be posted: that is the rule the whole posting step exists for.
            ("delivery_items", "ck_delivery_items_posted", "status <> 'posted' OR request_item_id IS NOT NULL"),
            ("delivery_files", "ck_delivery_files_page_no", "page_no >= 1"),
            ("substitutions", "ck_substitutions_times_used", "times_used >= 0"),
            ("substitutions", "ck_substitutions_names", "ordered_name_normalized <> '' AND delivered_name_normalized <> ''"),
            ("match_dictionary", "ck_match_dictionary_source", "source IN ('office_answer', 'manual', 'substitution')"),
            ("questions", "ck_questions_kind", "kind IN ('choose_position', 'unordered', 'quantity')"),
            ("questions", "ck_questions_status", "status IN ('open', 'resolved')"),
            ("questions", "ck_questions_resolved", "status <> 'resolved' OR resolved_at IS NOT NULL"),
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "deliveries",
                schema: "materials",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    public_id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    object_id = table.Column<long>(type: "bigint", nullable: false),
                    request_id = table.Column<long>(type: "bigint", nullable: true),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    doc_no = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    doc_date = table.Column<DateOnly>(type: "date", nullable: true),
                    supplier = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    total_doc_kop = table.Column<long>(type: "bigint", nullable: true),
                    vat_included = table.Column<bool>(type: "boolean", nullable: false),
                    reported_by = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    reject_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    rejected_by = table.Column<long>(type: "bigint", nullable: true),
                    ai_run_id = table.Column<long>(type: "bigint", nullable: true),
                    approval_id = table.Column<long>(type: "bigint", nullable: true),
                    is_unrequested = table.Column<bool>(type: "boolean", nullable: false),
                    telegram_file_unique_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    card_message_id = table.Column<int>(type: "integer", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    posted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    posted_by = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_deliveries", x => x.id);
                    table.ForeignKey(
                        name: "fk_deliveries_ai_runs_ai_run_id",
                        column: x => x.ai_run_id,
                        principalSchema: "core",
                        principalTable: "ai_runs",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_deliveries_objects_object_id",
                        column: x => x.object_id,
                        principalSchema: "core",
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_deliveries_requests_request_id",
                        column: x => x.request_id,
                        principalSchema: "materials",
                        principalTable: "requests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_deliveries_users_posted_by",
                        column: x => x.posted_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_deliveries_users_rejected_by",
                        column: x => x.rejected_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_deliveries_users_reported_by",
                        column: x => x.reported_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "match_dictionary",
                schema: "materials",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    doc_text_normalized = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    supplier_normalized = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    object_id = table.Column<long>(type: "bigint", nullable: true),
                    resource_item_pos_no = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    target_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    source = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_match_dictionary", x => x.id);
                    table.ForeignKey(
                        name: "fk_match_dictionary_objects_object_id",
                        column: x => x.object_id,
                        principalSchema: "core",
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "substitutions",
                schema: "materials",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    object_id = table.Column<long>(type: "bigint", nullable: true),
                    supplier_normalized = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ordered_resource_item_id = table.Column<long>(type: "bigint", nullable: true),
                    ordered_name_normalized = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    delivered_name_normalized = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    confirmed_by_foreman = table.Column<long>(type: "bigint", nullable: true),
                    confirmed_by_office = table.Column<long>(type: "bigint", nullable: true),
                    confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    times_used = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_substitutions", x => x.id);
                    table.ForeignKey(
                        name: "fk_substitutions_objects_object_id",
                        column: x => x.object_id,
                        principalSchema: "core",
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_substitutions_resource_items_ordered_resource_item_id",
                        column: x => x.ordered_resource_item_id,
                        principalSchema: "materials",
                        principalTable: "resource_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_substitutions_users_confirmed_by_foreman",
                        column: x => x.confirmed_by_foreman,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_substitutions_users_confirmed_by_office",
                        column: x => x.confirmed_by_office,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "delivery_files",
                schema: "materials",
                columns: table => new
                {
                    delivery_id = table.Column<long>(type: "bigint", nullable: false),
                    file_id = table.Column<long>(type: "bigint", nullable: false),
                    page_no = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_delivery_files", x => new { x.delivery_id, x.file_id });
                    table.ForeignKey(
                        name: "fk_delivery_files_deliveries_delivery_id",
                        column: x => x.delivery_id,
                        principalSchema: "materials",
                        principalTable: "deliveries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_delivery_files_files_file_id",
                        column: x => x.file_id,
                        principalSchema: "core",
                        principalTable: "files",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "delivery_items",
                schema: "materials",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    delivery_id = table.Column<long>(type: "bigint", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    name_in_doc = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    unit = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    qty = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    price_kop = table.Column<long>(type: "bigint", nullable: true),
                    sum_kop = table.Column<long>(type: "bigint", nullable: true),
                    request_item_id = table.Column<long>(type: "bigint", nullable: true),
                    resource_item_id = table.Column<long>(type: "bigint", nullable: true),
                    match_kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    match_confidence = table.Column<decimal>(type: "numeric(4,3)", precision: 4, scale: 3, nullable: false),
                    is_substitution = table.Column<bool>(type: "boolean", nullable: false),
                    substitution_id = table.Column<long>(type: "bigint", nullable: true),
                    surplus_qty = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    shortage_qty = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: true),
                    status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_delivery_items", x => x.id);
                    table.ForeignKey(
                        name: "fk_delivery_items_deliveries_delivery_id",
                        column: x => x.delivery_id,
                        principalSchema: "materials",
                        principalTable: "deliveries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_delivery_items_request_items_request_item_id",
                        column: x => x.request_item_id,
                        principalSchema: "materials",
                        principalTable: "request_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_delivery_items_resource_items_resource_item_id",
                        column: x => x.resource_item_id,
                        principalSchema: "materials",
                        principalTable: "resource_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_delivery_items_substitutions_substitution_id",
                        column: x => x.substitution_id,
                        principalSchema: "materials",
                        principalTable: "substitutions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "questions",
                schema: "materials",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    delivery_item_id = table.Column<long>(type: "bigint", nullable: false),
                    object_id = table.Column<long>(type: "bigint", nullable: false),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    question = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    options = table.Column<string>(type: "jsonb", nullable: true),
                    answer = table.Column<string>(type: "jsonb", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    approval_id = table.Column<long>(type: "bigint", nullable: true),
                    asked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    resolved_by = table.Column<long>(type: "bigint", nullable: true),
                    resolved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_questions", x => x.id);
                    table.ForeignKey(
                        name: "fk_questions_delivery_items_delivery_item_id",
                        column: x => x.delivery_item_id,
                        principalSchema: "materials",
                        principalTable: "delivery_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_questions_objects_object_id",
                        column: x => x.object_id,
                        principalSchema: "core",
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_questions_users_resolved_by",
                        column: x => x.resolved_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_deliveries_ai_run_id",
                schema: "materials",
                table: "deliveries",
                column: "ai_run_id");

            migrationBuilder.CreateIndex(
                name: "ix_deliveries_object_id_status",
                schema: "materials",
                table: "deliveries",
                columns: new[] { "object_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_deliveries_posted_by",
                schema: "materials",
                table: "deliveries",
                column: "posted_by");

            migrationBuilder.CreateIndex(
                name: "ix_deliveries_public_id",
                schema: "materials",
                table: "deliveries",
                column: "public_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_deliveries_rejected_by",
                schema: "materials",
                table: "deliveries",
                column: "rejected_by");

            migrationBuilder.CreateIndex(
                name: "ix_deliveries_reported_by_created_at",
                schema: "materials",
                table: "deliveries",
                columns: new[] { "reported_by", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_deliveries_request_id",
                schema: "materials",
                table: "deliveries",
                column: "request_id");

            migrationBuilder.CreateIndex(
                name: "ix_deliveries_telegram_file_unique_id",
                schema: "materials",
                table: "deliveries",
                column: "telegram_file_unique_id",
                unique: true,
                filter: "telegram_file_unique_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_delivery_files_file_id",
                schema: "materials",
                table: "delivery_files",
                column: "file_id");

            migrationBuilder.CreateIndex(
                name: "ix_delivery_items_delivery_id_line_no",
                schema: "materials",
                table: "delivery_items",
                columns: new[] { "delivery_id", "line_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_delivery_items_request_item_id",
                schema: "materials",
                table: "delivery_items",
                column: "request_item_id",
                filter: "status = 'posted'");

            migrationBuilder.CreateIndex(
                name: "ix_delivery_items_resource_item_id",
                schema: "materials",
                table: "delivery_items",
                column: "resource_item_id");

            migrationBuilder.CreateIndex(
                name: "ix_delivery_items_substitution_id",
                schema: "materials",
                table: "delivery_items",
                column: "substitution_id");

            migrationBuilder.CreateIndex(
                name: "ix_match_dictionary_doc_text_normalized_supplier_normalized_ob~",
                schema: "materials",
                table: "match_dictionary",
                columns: new[] { "doc_text_normalized", "supplier_normalized", "object_id" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_match_dictionary_object_id",
                schema: "materials",
                table: "match_dictionary",
                column: "object_id");

            migrationBuilder.CreateIndex(
                name: "ix_questions_delivery_item_id",
                schema: "materials",
                table: "questions",
                column: "delivery_item_id");

            migrationBuilder.CreateIndex(
                name: "ix_questions_object_id_status",
                schema: "materials",
                table: "questions",
                columns: new[] { "object_id", "status" });

            migrationBuilder.CreateIndex(
                name: "ix_questions_resolved_by",
                schema: "materials",
                table: "questions",
                column: "resolved_by");

            migrationBuilder.CreateIndex(
                name: "ix_substitutions_confirmed_by_foreman",
                schema: "materials",
                table: "substitutions",
                column: "confirmed_by_foreman");

            migrationBuilder.CreateIndex(
                name: "ix_substitutions_confirmed_by_office",
                schema: "materials",
                table: "substitutions",
                column: "confirmed_by_office");

            migrationBuilder.CreateIndex(
                name: "ix_substitutions_delivered_name_normalized",
                schema: "materials",
                table: "substitutions",
                column: "delivered_name_normalized");

            migrationBuilder.CreateIndex(
                name: "ix_substitutions_object_id",
                schema: "materials",
                table: "substitutions",
                column: "object_id");

            migrationBuilder.CreateIndex(
                name: "ix_substitutions_ordered_name_normalized_delivered_name_normal~",
                schema: "materials",
                table: "substitutions",
                columns: new[] { "ordered_name_normalized", "delivered_name_normalized", "supplier_normalized", "object_id" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_substitutions_ordered_resource_item_id",
                schema: "materials",
                table: "substitutions",
                column: "ordered_resource_item_id");
            foreach ((string table, string name, string check) in Checks)
            {
                migrationBuilder.Sql($"ALTER TABLE {MaterialsDbContext.Schema}.{table} ADD CONSTRAINT {name} CHECK ({check})");
            }

            // A document that was rejected is as much a fact about the site as one that was posted (SECURITY §2).
            migrationBuilder.ForbidDeleteOnAllTables(MaterialsDbContext.Schema, MaterialsDbContext.DeletableTables);

            // From here on the view counts what has actually been delivered, so a request position moves itself.
            migrationBuilder.Sql(DeliveredItemsSql);

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "delivery_files",
                schema: "materials");

            migrationBuilder.DropTable(
                name: "match_dictionary",
                schema: "materials");

            migrationBuilder.DropTable(
                name: "questions",
                schema: "materials");

            migrationBuilder.DropTable(
                name: "delivery_items",
                schema: "materials");

            migrationBuilder.DropTable(
                name: "deliveries",
                schema: "materials");

            migrationBuilder.DropTable(
                name: "substitutions",
                schema: "materials");
        }
    }
}
