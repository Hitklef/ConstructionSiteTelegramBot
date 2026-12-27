using System;
using IBK.Bots.Materials.Infrastructure.Reports;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IBK.Bots.Materials.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// The estimator's hand on the sheet (plan/15 §14, 2026-10-19): a position can be struck off, marked as run out,
    /// put back, or written anew under a free number, without a new file. Three pairs of nullable columns on
    /// <c>resource_items</c> say who did what and when; the unique number is unique among the live positions only, so
    /// a struck-off position keeps its row and a new material may take its number; <c>request_items.exhausted</c> is
    /// the ⛔ a foreman's line carries when the position had run out. <c>v_resource_balance</c> no longer adds what was
    /// asked for under a struck-off material to whatever is written under the number next, and a position added by
    /// hand counts only its own requests; <c>v_request_items</c> grows the flag at its end; the positions report
    /// grows a «Стан» column and keeps a struck-off material as its own row. Expand-only: columns, an index replaced
    /// by a filtered one (allowed — MigrationSafetyTests), checks, view replacements, one function replaced whole.
    /// <para>
    /// The view bodies are written here, not read from anywhere else: a migration is a snapshot of one moment. The
    /// function comes from <see cref="MaterialsReportFunctions"/> — the current body here, the body of 2026-10-13 in
    /// <c>Acts</c> (<see cref="MaterialsReportFunctions.PositionsSqlAsOfActs"/>) — because the comment the renderers
    /// read and the body must agree, and because the first run of this migration on a fresh database is what showed
    /// that a migration installing «the current function» reads columns a later migration adds.
    /// </para>
    /// </summary>
    public partial class SheetPositionStates : Migration
    {
        private const string ItemsSql = """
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
               i.close_reason,
               i.exhausted
        FROM materials.request_items i
        JOIN materials.requests r ON r.id = i.request_id
        """;

        private const string BalanceSql = """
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
              AND was.removed_at IS NULL
              AND (was.id = p.id OR p.added_at IS NULL)
        LEFT JOIN materials.request_items i
               ON i.resource_item_id = was.id
              AND i.rejected_at IS NULL
              AND i.cancelled_at IS NULL
        WHERE p.removed_at IS NULL
        GROUP BY p.id, p.object_id, p.version_id, p.pos_no, p.name, p.unit, p.qty_plan
        """;

        /// <summary>The two views as <c>RequestClosing</c> left them, for <see cref="Down"/>.</summary>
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

        private const string BalanceBeforeSql = """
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

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach ((string column, string type) in new[]
            {
                ("added_at", "timestamp with time zone"),
                ("exhausted_at", "timestamp with time zone"),
                ("removed_at", "timestamp with time zone"),
            })
            {
                migrationBuilder.AddColumn<DateTimeOffset>(
                    name: column,
                    schema: "materials",
                    table: "resource_items",
                    type: type,
                    nullable: true);
            }

            foreach (string actor in new[] { "added_by", "exhausted_by", "removed_by" })
            {
                migrationBuilder.AddColumn<long>(
                    name: actor,
                    schema: "materials",
                    table: "resource_items",
                    type: "bigint",
                    nullable: true);

                migrationBuilder.CreateIndex(
                    name: "ix_resource_items_" + actor,
                    schema: "materials",
                    table: "resource_items",
                    column: actor);

                migrationBuilder.AddForeignKey(
                    name: "fk_resource_items_users_" + actor,
                    schema: "materials",
                    table: "resource_items",
                    column: actor,
                    principalSchema: "core",
                    principalTable: "users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            }

            // The number is unique among the live positions only: a struck-off row keeps its number, and a new
            // material may be written under it in the same version.
            migrationBuilder.DropIndex(
                name: "ix_resource_items_version_id_pos_no",
                schema: "materials",
                table: "resource_items");

            migrationBuilder.CreateIndex(
                name: "ix_resource_items_version_id_pos_no",
                schema: "materials",
                table: "resource_items",
                columns: new[] { "version_id", "pos_no" },
                unique: true,
                filter: "removed_at IS NULL");

            // Every mark is somebody's.
            migrationBuilder.Sql("ALTER TABLE materials.resource_items ADD CONSTRAINT ck_resource_items_added CHECK (added_at IS NULL OR added_by IS NOT NULL)");
            migrationBuilder.Sql("ALTER TABLE materials.resource_items ADD CONSTRAINT ck_resource_items_exhausted CHECK (exhausted_at IS NULL OR exhausted_by IS NOT NULL)");
            migrationBuilder.Sql("ALTER TABLE materials.resource_items ADD CONSTRAINT ck_resource_items_removed CHECK (removed_at IS NULL OR removed_by IS NOT NULL)");

            migrationBuilder.AddColumn<bool>(
                name: "exhausted",
                schema: "materials",
                table: "request_items",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.Sql(ItemsSql);
            migrationBuilder.Sql(BalanceSql);

            // The function's row type grows a column, which CREATE OR REPLACE refuses: it is dropped and made again,
            // with the comment that labels the new column.
            migrationBuilder.Sql($"DROP FUNCTION IF EXISTS {MaterialsReportFunctions.Positions}(bigint[])");
            migrationBuilder.Sql(MaterialsReportFunctions.PositionsSql);
            migrationBuilder.Sql(MaterialsReportFunctions.PositionsCommentSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"DROP FUNCTION IF EXISTS {MaterialsReportFunctions.Positions}(bigint[])");
            migrationBuilder.Sql(MaterialsReportFunctions.PositionsSqlAsOfActs);
            migrationBuilder.Sql(MaterialsReportFunctions.PositionsCommentSql);

            // The views read the columns this takes away, so they go first and come back as they were.
            migrationBuilder.Sql("DROP VIEW IF EXISTS materials.v_resource_balance");
            migrationBuilder.Sql("DROP VIEW IF EXISTS materials.v_request_items");
            migrationBuilder.Sql(ItemsBeforeSql);
            migrationBuilder.Sql(BalanceBeforeSql);

            migrationBuilder.DropColumn(
                name: "exhausted",
                schema: "materials",
                table: "request_items");

            migrationBuilder.Sql("ALTER TABLE materials.resource_items DROP CONSTRAINT ck_resource_items_removed");
            migrationBuilder.Sql("ALTER TABLE materials.resource_items DROP CONSTRAINT ck_resource_items_exhausted");
            migrationBuilder.Sql("ALTER TABLE materials.resource_items DROP CONSTRAINT ck_resource_items_added");

            // The plain unique index comes back. A struck-off row that shares its number with what was written under
            // it afterwards cannot be held by it, and rows of this schema are never deleted (the forbid-delete
            // trigger): such a rollback stops here, loudly, rather than losing either row.
            migrationBuilder.DropIndex(
                name: "ix_resource_items_version_id_pos_no",
                schema: "materials",
                table: "resource_items");

            migrationBuilder.CreateIndex(
                name: "ix_resource_items_version_id_pos_no",
                schema: "materials",
                table: "resource_items",
                columns: new[] { "version_id", "pos_no" },
                unique: true);

            foreach (string actor in new[] { "added_by", "exhausted_by", "removed_by" })
            {
                migrationBuilder.DropForeignKey(
                    name: "fk_resource_items_users_" + actor,
                    schema: "materials",
                    table: "resource_items");

                migrationBuilder.DropIndex(
                    name: "ix_resource_items_" + actor,
                    schema: "materials",
                    table: "resource_items");

                migrationBuilder.DropColumn(
                    name: actor,
                    schema: "materials",
                    table: "resource_items");
            }

            foreach (string column in new[] { "added_at", "exhausted_at", "removed_at" })
            {
                migrationBuilder.DropColumn(
                    name: column,
                    schema: "materials",
                    table: "resource_items");
            }
        }
    }
}
