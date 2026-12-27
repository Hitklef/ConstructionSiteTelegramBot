using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IBK.Bots.Materials.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// «🔒 Закрити заявку» (plan/15 §10, DB_SCHEMA §8, 2026-10-07): a request line can be closed by hand with less than
    /// was ordered — who, when and why — and is then done. <c>v_request_items</c> reads a closed line as <c>done</c> and
    /// shows the closing columns at its end (a replaced view only grows at the end); <c>v_resource_balance</c> counts a
    /// closed line by what arrived, so the rest is free to ask for again. The trail gets the event <c>closed</c>.
    /// Expand-only: three nullable columns, two checks, a wider check, two view replacements.
    /// <para>
    /// The view bodies are written here, not read from <c>MaterialsViews</c>: a migration is a snapshot of one moment.
    /// </para>
    /// </summary>
    public partial class RequestClosing : Migration
    {
        private const string ClosedItemsSql = """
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
                   WHEN i.closed_at IS NOT NULL THEN 'done'
                   WHEN coalesce((SELECT sum(d.qty) FROM materials.delivery_items d
                                  WHERE d.request_item_id = i.id AND d.status = 'posted'), 0) > 0 THEN 'partial'
                   WHEN i.ordered_at IS NOT NULL THEN 'ordered'
                   WHEN i.approved_at IS NOT NULL THEN 'approved'
                   ELSE 'new'
               END AS status,
               i.closed_at,
               i.closed_by,
               i.close_reason
        FROM materials.request_items i
        JOIN materials.requests r ON r.id = i.request_id
        """;

        private const string ClosedBalanceSql = """
        CREATE OR REPLACE VIEW materials.v_resource_balance AS
        SELECT p.id AS resource_item_id,
               p.object_id,
               p.version_id,
               p.pos_no,
               p.name,
               p.unit,
               p.qty_plan,
               coalesce(sum(CASE WHEN i.closed_at IS NULL THEN i.qty_ordered ELSE
                       coalesce((SELECT sum(d.qty) FROM materials.delivery_items d
                                 WHERE d.request_item_id = i.id AND d.status = 'posted'), 0) END), 0)::numeric(18,3) AS qty_requested,
               greatest(p.qty_plan - coalesce(sum(CASE WHEN i.closed_at IS NULL THEN i.qty_ordered ELSE
                       coalesce((SELECT sum(d.qty) FROM materials.delivery_items d
                                 WHERE d.request_item_id = i.id AND d.status = 'posted'), 0) END), 0), 0)::numeric(18,3) AS qty_left
        FROM materials.resource_items p
        JOIN materials.resource_versions v ON v.id = p.version_id AND v.is_current
        LEFT JOIN materials.resource_items was
               ON was.object_id = p.object_id
              AND was.pos_no = p.pos_no
              AND lower(btrim(was.unit)) = lower(btrim(p.unit))
        LEFT JOIN materials.request_items i
               ON i.resource_item_id = was.id
              AND i.rejected_at IS NULL
              AND i.cancelled_at IS NULL
        GROUP BY p.id, p.object_id, p.version_id, p.pos_no, p.name, p.unit, p.qty_plan
        """;

        /// <summary>The two views as the migration before this one left them, for <see cref="Down"/>.</summary>
        private const string ItemsBeforeSql = """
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

        private const string BalanceBeforeSql = """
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
        LEFT JOIN materials.resource_items was
               ON was.object_id = p.object_id
              AND was.pos_no = p.pos_no
              AND lower(btrim(was.unit)) = lower(btrim(p.unit))
        LEFT JOIN materials.request_items i
               ON i.resource_item_id = was.id
              AND i.rejected_at IS NULL
              AND i.cancelled_at IS NULL
        GROUP BY p.id, p.object_id, p.version_id, p.pos_no, p.name, p.unit, p.qty_plan
        """;

        private const string EventsNow = "event IN ('created', 'approved', 'rejected', 'ordered', 'expected_date_set', 'cancelled', 'delivered', 'closed')";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "close_reason",
                schema: "materials",
                table: "request_items",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "closed_at",
                schema: "materials",
                table: "request_items",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "closed_by",
                schema: "materials",
                table: "request_items",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_request_items_closed_by",
                schema: "materials",
                table: "request_items",
                column: "closed_by");

            migrationBuilder.AddForeignKey(
                name: "fk_request_items_users_closed_by",
                schema: "materials",
                table: "request_items",
                column: "closed_by",
                principalSchema: "core",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // A closing is somebody's, with a reason; a refused or withdrawn line was never there to close.
            migrationBuilder.Sql("ALTER TABLE materials.request_items ADD CONSTRAINT ck_request_items_closed CHECK (closed_at IS NULL OR (closed_by IS NOT NULL AND close_reason IS NOT NULL))");
            migrationBuilder.Sql("ALTER TABLE materials.request_items ADD CONSTRAINT ck_request_items_closed_open CHECK (closed_at IS NULL OR (rejected_at IS NULL AND cancelled_at IS NULL AND approved_at IS NOT NULL))");
            migrationBuilder.Sql("ALTER TABLE materials.request_events DROP CONSTRAINT ck_request_events_event");
            migrationBuilder.Sql($"ALTER TABLE materials.request_events ADD CONSTRAINT ck_request_events_event CHECK ({EventsNow})");

            migrationBuilder.Sql(ClosedItemsSql);
            migrationBuilder.Sql(ClosedBalanceSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The views read the columns this takes away, so they go first and come back as they were.
            migrationBuilder.Sql("DROP VIEW IF EXISTS materials.v_resource_balance");
            migrationBuilder.Sql("DROP VIEW IF EXISTS materials.v_request_items");
            migrationBuilder.Sql(ItemsBeforeSql);
            migrationBuilder.Sql(BalanceBeforeSql);
            // The trail keeps its «closed» events — rows here are never deleted — so the wider check stays.
            migrationBuilder.Sql("ALTER TABLE materials.request_items DROP CONSTRAINT ck_request_items_closed_open");
            migrationBuilder.Sql("ALTER TABLE materials.request_items DROP CONSTRAINT ck_request_items_closed");

            migrationBuilder.DropForeignKey(
                name: "fk_request_items_users_closed_by",
                schema: "materials",
                table: "request_items");

            migrationBuilder.DropIndex(
                name: "ix_request_items_closed_by",
                schema: "materials",
                table: "request_items");

            migrationBuilder.DropColumn(
                name: "close_reason",
                schema: "materials",
                table: "request_items");

            migrationBuilder.DropColumn(
                name: "closed_at",
                schema: "materials",
                table: "request_items");

            migrationBuilder.DropColumn(
                name: "closed_by",
                schema: "materials",
                table: "request_items");
        }
    }
}
