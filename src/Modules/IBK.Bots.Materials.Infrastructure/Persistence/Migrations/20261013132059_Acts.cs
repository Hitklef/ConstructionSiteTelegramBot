using System;
using IBK.Bots.Core.Data.Migrations;
using IBK.Bots.Core.Data.Startup;
using IBK.Bots.Materials.Infrastructure.Reports;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace IBK.Bots.Materials.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Acts of completed work and the materials report (plan/15 §13, DB_SCHEMA §4/§5, 2026-10-13): <c>acts</c> — one upload of
    /// one act, superseded by a later upload of the same number — and <c>act_items</c>, the quantity each act closes per
    /// position; and the four <c>reports.materials_*</c> functions the materials workbook and 📈 Звіти read. Expand-only:
    /// two tables (deletes forbidden, as on every table of the schema), three checks, four functions.
    /// </summary>
    public partial class Acts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "acts",
                schema: "materials",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    object_id = table.Column<long>(type: "bigint", nullable: false),
                    act_no = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    act_date = table.Column<DateOnly>(type: "date", nullable: false),
                    uploaded_by = table.Column<long>(type: "bigint", nullable: true),
                    uploaded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    source_file_id = table.Column<long>(type: "bigint", nullable: true),
                    positions = table.Column<int>(type: "integer", nullable: false),
                    superseded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    superseded_by = table.Column<long>(type: "bigint", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_acts", x => x.id);
                    table.ForeignKey(
                        name: "fk_acts_acts_superseded_by",
                        column: x => x.superseded_by,
                        principalSchema: "materials",
                        principalTable: "acts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_acts_files_source_file_id",
                        column: x => x.source_file_id,
                        principalSchema: "core",
                        principalTable: "files",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_acts_objects_object_id",
                        column: x => x.object_id,
                        principalSchema: "core",
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_acts_users_uploaded_by",
                        column: x => x.uploaded_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "act_items",
                schema: "materials",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    act_id = table.Column<long>(type: "bigint", nullable: false),
                    object_id = table.Column<long>(type: "bigint", nullable: false),
                    pos_no = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    unit = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    qty = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_act_items", x => x.id);
                    table.ForeignKey(
                        name: "fk_act_items_acts_act_id",
                        column: x => x.act_id,
                        principalSchema: "materials",
                        principalTable: "acts",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_act_items_objects_object_id",
                        column: x => x.object_id,
                        principalSchema: "core",
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_act_items_act_id_pos_no",
                schema: "materials",
                table: "act_items",
                columns: new[] { "act_id", "pos_no" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_act_items_object_id_pos_no",
                schema: "materials",
                table: "act_items",
                columns: new[] { "object_id", "pos_no" });

            migrationBuilder.CreateIndex(
                name: "ix_acts_object_id_act_date",
                schema: "materials",
                table: "acts",
                columns: new[] { "object_id", "act_date" });

            migrationBuilder.CreateIndex(
                name: "ix_acts_object_id_act_no",
                schema: "materials",
                table: "acts",
                columns: new[] { "object_id", "act_no" },
                filter: "superseded_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_acts_source_file_id",
                schema: "materials",
                table: "acts",
                column: "source_file_id");

            migrationBuilder.CreateIndex(
                name: "ix_acts_superseded_by",
                schema: "materials",
                table: "acts",
                column: "superseded_by");

            migrationBuilder.CreateIndex(
                name: "ix_acts_uploaded_by",
                schema: "materials",
                table: "acts",
                column: "uploaded_by");

            migrationBuilder.Sql("ALTER TABLE materials.acts ADD CONSTRAINT ck_acts_positions CHECK (positions >= 0)");
            migrationBuilder.Sql("ALTER TABLE materials.acts ADD CONSTRAINT ck_acts_superseded CHECK (superseded_at IS NULL OR superseded_by IS NOT NULL)");
            migrationBuilder.Sql("ALTER TABLE materials.act_items ADD CONSTRAINT ck_act_items_qty CHECK (qty > 0)");
            migrationBuilder.ForbidDeleteOn(MaterialsDbContext.Schema, "acts");
            migrationBuilder.ForbidDeleteOn(MaterialsDbContext.Schema, "act_items");

            migrationBuilder.EnsureSchema(name: DatabaseGrants.ReportsSchema);
            // The functions as they were on this day (2026-10-19: the positions function has since grown a column that
            // reads what SheetPositionStates adds, and a fresh database runs this migration first).
            foreach (string statement in MaterialsReportFunctions.AllAsOfActs)
            {
                migrationBuilder.Sql(statement);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (string statement in MaterialsReportFunctions.Dropped)
            {
                migrationBuilder.Sql(statement);
            }

            migrationBuilder.DropTable(
                name: "act_items",
                schema: "materials");

            migrationBuilder.DropTable(
                name: "acts",
                schema: "materials");
        }
    }
}
