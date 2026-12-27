using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IBK.Bots.Materials.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// <c>v_resource_balance</c> counts what was asked for against every version of an object's sheet, by position
    /// number (DB_SCHEMA §4). Until this migration a request counted only against the version it was made on, so
    /// the office importing a corrected estimate gave the whole plan back: a foreman who had asked for 50 of 120 bags
    /// saw «залишок 150» after the plan became 150, instead of 100. A number whose unit changed between versions is
    /// a different quantity and is not added up. The view keeps its columns, so this is a replacement, not a drop —
    /// expand-only, as every migration since part 26 is (MigrationSafetyTests).
    /// <para>
    /// Both bodies are written here, not read from <c>MaterialsViews</c>: a migration is a snapshot of one moment,
    /// and the view's next change must not rewrite what this one did.
    /// </para>
    /// </summary>
    public partial class ResourceBalanceAcrossVersions : Migration
    {
        private const string AcrossVersionsSql = """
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

        /// <summary>The view as <c>InitialMaterials</c> created it: requests against the current version only.</summary>
        private const string CurrentVersionOnlySql = """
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
            migrationBuilder.Sql(AcrossVersionsSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(CurrentVersionOnlySql);
        }
    }
}
