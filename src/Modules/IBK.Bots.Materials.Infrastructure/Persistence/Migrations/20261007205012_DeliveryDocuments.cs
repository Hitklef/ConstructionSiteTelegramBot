using System;
using IBK.Bots.Core.Data.Migrations;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace IBK.Bots.Materials.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// One submission, several papers (plan/16 §10, DB_SCHEMA §8, 2026-10-07): the foreman photographs one or more
    /// delivery notes as one submission, and each paper the model finds on the pages is a row of
    /// <c>delivery_documents</c> — its number, date, supplier, total and the pages it is on — with
    /// <c>delivery_items.document_id</c> saying which paper a line is on. The header columns of <c>deliveries</c> keep the
    /// one paper's values when there is one, so everything that reads them still reads the right thing. Expand-only: a
    /// table (deletes forbidden, as on every table of the schema) and a nullable column.
    /// </summary>
    public partial class DeliveryDocuments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "document_id",
                schema: "materials",
                table: "delivery_items",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "delivery_documents",
                schema: "materials",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    delivery_id = table.Column<long>(type: "bigint", nullable: false),
                    no = table.Column<int>(type: "integer", nullable: false),
                    doc_no = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    doc_date = table.Column<DateOnly>(type: "date", nullable: true),
                    supplier = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    total_doc_kop = table.Column<long>(type: "bigint", nullable: true),
                    vat_included = table.Column<bool>(type: "boolean", nullable: false),
                    first_page = table.Column<int>(type: "integer", nullable: false),
                    last_page = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_delivery_documents", x => x.id);
                    table.ForeignKey(
                        name: "fk_delivery_documents_deliveries_delivery_id",
                        column: x => x.delivery_id,
                        principalSchema: "materials",
                        principalTable: "deliveries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_delivery_items_document_id",
                schema: "materials",
                table: "delivery_items",
                column: "document_id");

            migrationBuilder.CreateIndex(
                name: "ix_delivery_documents_delivery_id_no",
                schema: "materials",
                table: "delivery_documents",
                columns: new[] { "delivery_id", "no" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_delivery_items_delivery_documents_document_id",
                schema: "materials",
                table: "delivery_items",
                column: "document_id",
                principalSchema: "materials",
                principalTable: "delivery_documents",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("ALTER TABLE materials.delivery_documents ADD CONSTRAINT ck_delivery_documents_pages CHECK (no >= 1 AND first_page >= 1 AND last_page >= first_page)");
            migrationBuilder.Sql("ALTER TABLE materials.delivery_documents ADD CONSTRAINT ck_delivery_documents_total CHECK (total_doc_kop IS NULL OR total_doc_kop >= 0)");
            migrationBuilder.ForbidDeleteOn(MaterialsDbContext.Schema, "delivery_documents");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_delivery_items_delivery_documents_document_id",
                schema: "materials",
                table: "delivery_items");

            migrationBuilder.DropTable(
                name: "delivery_documents",
                schema: "materials");

            migrationBuilder.DropIndex(
                name: "ix_delivery_items_document_id",
                schema: "materials",
                table: "delivery_items");

            migrationBuilder.DropColumn(
                name: "document_id",
                schema: "materials",
                table: "delivery_items");
        }
    }
}
