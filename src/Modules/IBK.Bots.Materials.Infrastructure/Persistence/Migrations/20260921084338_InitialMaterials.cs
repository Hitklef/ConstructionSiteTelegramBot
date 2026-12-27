using System;
using IBK.Bots.Core.Data.Migrations;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace IBK.Bots.Materials.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Schema <c>materials</c>, the request half (DB_SCHEMA §4, plan/15): the versioned resource sheet with one
    /// current version per object, the requests and their positions with the whole trail of what happened to each,
    /// the vocabularies and counts as CHECKs, the forbid-delete trigger on every table, and the two views that
    /// compute a status rather than store one.
    /// </summary>
    public partial class InitialMaterials : Migration
    {
        /// <summary>What the database refuses whatever the code does (SECURITY §2, part 24).</summary>
        internal static readonly (string Table, string Name, string Check)[] Checks =
        [
            ("resource_versions", "ck_resource_versions_version_no", "version_no >= 1"),
            ("resource_versions", "ck_resource_versions_positions", "positions >= 0"),
            ("resource_items", "ck_resource_items_qty_plan", "qty_plan > 0"),
            ("resource_items", "ck_resource_items_price", "price_plan_kop >= 0"),
            ("requests", "ck_requests_public_id", "public_id <> ''"),
            ("request_items", "ck_request_items_line_no", "line_no >= 1"),
            ("request_items", "ck_request_items_qty", "qty_ordered > 0"),
            // A line is approved or refused, never both, and a refusal without a reason is not a refusal.
            ("request_items", "ck_request_items_verdict", "approved_at IS NULL OR rejected_at IS NULL"),
            ("request_items", "ck_request_items_reject_comment", "rejected_at IS NULL OR reject_comment IS NOT NULL"),
            ("request_items", "ck_request_items_ordered", "ordered_at IS NULL OR approved_at IS NOT NULL"),
            ("request_items", "ck_request_items_cancelled", "cancelled_at IS NULL OR cancelled_by IS NOT NULL"),
            ("request_events", "ck_request_events_event", "event IN ('created', 'approved', 'rejected', 'ordered', 'expected_date_set', 'cancelled', 'delivered')"),
        ];


        /// <summary>
        /// The two views exactly as this migration created them. A migration is a snapshot of one moment, so it
        /// carries its own SQL rather than reading <c>MaterialsViews</c>: part 16 rewrote <c>v_request_items</c> to
        /// count what has been delivered, and a database being built from scratch cannot create that view before the
        /// delivery tables of the migration after this one exist.
        /// </summary>
        private const string RequestItemsSql = """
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
               0::numeric(18,3) AS qty_delivered,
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
                   WHEN i.ordered_at IS NOT NULL THEN 'ordered'
                   WHEN i.approved_at IS NOT NULL THEN 'approved'
                   ELSE 'new'
               END AS status
        FROM materials.request_items i
        JOIN materials.requests r ON r.id = i.request_id
        """;

        private const string ResourceBalanceSql = """
        CREATE OR REPLACE VIEW materials.v_resource_balance AS
        SELECT p.id AS resource_item_id,
               p.object_id,
               p.version_id,
               p.pos_no,
               p.name,
               p.unit,
               p.qty_plan,
               coalesce(sum(i.qty_ordered), 0)::numeric(18,3) AS qty_requested,
               greatest(p.qty_plan - coalesce(sum(i.qty_ordered), 0), 0)::numeric(18,3) AS qty_left
        FROM materials.resource_items p
        JOIN materials.resource_versions v ON v.id = p.version_id AND v.is_current
        LEFT JOIN materials.request_items i
               ON i.resource_item_id = p.id
              AND i.rejected_at IS NULL
              AND i.cancelled_at IS NULL
        GROUP BY p.id, p.object_id, p.version_id, p.pos_no, p.name, p.unit, p.qty_plan
        """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "materials");

            migrationBuilder.CreateTable(
                name: "requests",
                schema: "materials",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    public_id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    object_id = table.Column<long>(type: "bigint", nullable: false),
                    created_by = table.Column<long>(type: "bigint", nullable: false),
                    raw_text = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_requests", x => x.id);
                    table.ForeignKey(
                        name: "fk_requests_objects_object_id",
                        column: x => x.object_id,
                        principalSchema: "core",
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_requests_users_created_by",
                        column: x => x.created_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "resource_versions",
                schema: "materials",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    object_id = table.Column<long>(type: "bigint", nullable: false),
                    version_no = table.Column<int>(type: "integer", nullable: false),
                    is_current = table.Column<bool>(type: "boolean", nullable: false),
                    loaded_by = table.Column<long>(type: "bigint", nullable: true),
                    loaded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    source_file_id = table.Column<long>(type: "bigint", nullable: true),
                    note = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    positions = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_resource_versions", x => x.id);
                    table.ForeignKey(
                        name: "fk_resource_versions_files_source_file_id",
                        column: x => x.source_file_id,
                        principalSchema: "core",
                        principalTable: "files",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_resource_versions_objects_object_id",
                        column: x => x.object_id,
                        principalSchema: "core",
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_resource_versions_users_loaded_by",
                        column: x => x.loaded_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "resource_items",
                schema: "materials",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    version_id = table.Column<long>(type: "bigint", nullable: false),
                    object_id = table.Column<long>(type: "bigint", nullable: false),
                    pos_no = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    unit = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    qty_plan = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    price_plan_kop = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_resource_items", x => x.id);
                    table.ForeignKey(
                        name: "fk_resource_items_objects_object_id",
                        column: x => x.object_id,
                        principalSchema: "core",
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_resource_items_resource_versions_version_id",
                        column: x => x.version_id,
                        principalSchema: "materials",
                        principalTable: "resource_versions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "request_items",
                schema: "materials",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    request_id = table.Column<long>(type: "bigint", nullable: false),
                    object_id = table.Column<long>(type: "bigint", nullable: false),
                    line_no = table.Column<int>(type: "integer", nullable: false),
                    resource_item_id = table.Column<long>(type: "bigint", nullable: true),
                    pos_no = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    unit = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    qty_ordered = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    off_sheet = table.Column<bool>(type: "boolean", nullable: false),
                    over_plan = table.Column<bool>(type: "boolean", nullable: false),
                    approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    approved_by = table.Column<long>(type: "bigint", nullable: true),
                    rejected_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    rejected_by = table.Column<long>(type: "bigint", nullable: true),
                    reject_comment = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ordered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ordered_by = table.Column<long>(type: "bigint", nullable: true),
                    expected_date = table.Column<DateOnly>(type: "date", nullable: true),
                    comment = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancelled_by = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_request_items", x => x.id);
                    table.ForeignKey(
                        name: "fk_request_items_objects_object_id",
                        column: x => x.object_id,
                        principalSchema: "core",
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_request_items_requests_request_id",
                        column: x => x.request_id,
                        principalSchema: "materials",
                        principalTable: "requests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_request_items_resource_items_resource_item_id",
                        column: x => x.resource_item_id,
                        principalSchema: "materials",
                        principalTable: "resource_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_request_items_users_approved_by",
                        column: x => x.approved_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_request_items_users_cancelled_by",
                        column: x => x.cancelled_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_request_items_users_ordered_by",
                        column: x => x.ordered_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_request_items_users_rejected_by",
                        column: x => x.rejected_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "request_events",
                schema: "materials",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    request_item_id = table.Column<long>(type: "bigint", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    actor_user_id = table.Column<long>(type: "bigint", nullable: true),
                    @event = table.Column<string>(name: "event", type: "character varying(32)", maxLength: 32, nullable: false),
                    details = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_request_events", x => x.id);
                    table.ForeignKey(
                        name: "fk_request_events_request_items_request_item_id",
                        column: x => x.request_item_id,
                        principalSchema: "materials",
                        principalTable: "request_items",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_request_events_users_actor_user_id",
                        column: x => x.actor_user_id,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_request_events_actor_user_id",
                schema: "materials",
                table: "request_events",
                column: "actor_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_request_events_request_item_id_at",
                schema: "materials",
                table: "request_events",
                columns: new[] { "request_item_id", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_request_items_approved_by",
                schema: "materials",
                table: "request_items",
                column: "approved_by");

            migrationBuilder.CreateIndex(
                name: "ix_request_items_cancelled_by",
                schema: "materials",
                table: "request_items",
                column: "cancelled_by");

            migrationBuilder.CreateIndex(
                name: "ix_request_items_object_id_approved_at",
                schema: "materials",
                table: "request_items",
                columns: new[] { "object_id", "approved_at" },
                filter: "rejected_at IS NULL AND cancelled_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_request_items_ordered_by",
                schema: "materials",
                table: "request_items",
                column: "ordered_by");

            migrationBuilder.CreateIndex(
                name: "ix_request_items_rejected_by",
                schema: "materials",
                table: "request_items",
                column: "rejected_by");

            migrationBuilder.CreateIndex(
                name: "ix_request_items_request_id_line_no",
                schema: "materials",
                table: "request_items",
                columns: new[] { "request_id", "line_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_request_items_resource_item_id",
                schema: "materials",
                table: "request_items",
                column: "resource_item_id");

            migrationBuilder.CreateIndex(
                name: "ix_requests_created_by_created_at",
                schema: "materials",
                table: "requests",
                columns: new[] { "created_by", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_requests_object_id_created_at",
                schema: "materials",
                table: "requests",
                columns: new[] { "object_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_requests_public_id",
                schema: "materials",
                table: "requests",
                column: "public_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_resource_items_object_id_pos_no",
                schema: "materials",
                table: "resource_items",
                columns: new[] { "object_id", "pos_no" });

            migrationBuilder.CreateIndex(
                name: "ix_resource_items_version_id_pos_no",
                schema: "materials",
                table: "resource_items",
                columns: new[] { "version_id", "pos_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_resource_versions_loaded_by",
                schema: "materials",
                table: "resource_versions",
                column: "loaded_by");

            migrationBuilder.CreateIndex(
                name: "ix_resource_versions_object_id",
                schema: "materials",
                table: "resource_versions",
                column: "object_id",
                unique: true,
                filter: "is_current");

            migrationBuilder.CreateIndex(
                name: "ix_resource_versions_object_id_version_no",
                schema: "materials",
                table: "resource_versions",
                columns: new[] { "object_id", "version_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_resource_versions_source_file_id",
                schema: "materials",
                table: "resource_versions",
                column: "source_file_id");

            foreach ((string table, string name, string check) in Checks)
            {
                migrationBuilder.Sql($"ALTER TABLE {MaterialsDbContext.Schema}.{table} ADD CONSTRAINT {name} CHECK ({check})");
            }

            // A request lives for weeks and its trail is what the office answers questions with (SECURITY §2).
            migrationBuilder.ForbidDeleteOnAllTables(MaterialsDbContext.Schema, MaterialsDbContext.DeletableTables);

            // The status of a request position is read off its row every time, never stored beside it.
            migrationBuilder.Sql(RequestItemsSql);
            migrationBuilder.Sql(ResourceBalanceSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP VIEW IF EXISTS materials.v_resource_balance");
            migrationBuilder.Sql("DROP VIEW IF EXISTS materials.v_request_items");

            migrationBuilder.DropTable(
                name: "request_events",
                schema: "materials");

            migrationBuilder.DropTable(
                name: "request_items",
                schema: "materials");

            migrationBuilder.DropTable(
                name: "requests",
                schema: "materials");

            migrationBuilder.DropTable(
                name: "resource_items",
                schema: "materials");

            migrationBuilder.DropTable(
                name: "resource_versions",
                schema: "materials");
        }
    }
}
