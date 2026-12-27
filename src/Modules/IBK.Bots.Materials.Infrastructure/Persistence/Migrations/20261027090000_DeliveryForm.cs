using System;
using IBK.Bots.Materials.Infrastructure.Reports;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IBK.Bots.Materials.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// The delivery told on a form and the posting taken back (plan/16 §11, DB_SCHEMA §8, 2026-10-27). A document may
    /// come from the foreman's form (<c>source = 'foreman_form'</c>); a posted document may be reversed
    /// (<c>status = 'reversed'</c>, who, when, why; its posted lines <c>'reversed'</c>) — and since every delivered
    /// quantity is read off <c>delivery_items.status = 'posted'</c>, nothing else has to change for the request lines
    /// to open again. A line says where its price came from (<c>price_source</c>): plan money is never silent money.
    /// The receipts function gains that column at its end and shows reversed documents as «Сторновано».
    /// Expand-only: four nullable columns, three vocabularies widened, two checks, one function replaced.
    /// </summary>
    public partial class DeliveryForm : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "price_source",
                schema: "materials",
                table: "delivery_items",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "reverse_reason",
                schema: "materials",
                table: "deliveries",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "reversed_at",
                schema: "materials",
                table: "deliveries",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "reversed_by",
                schema: "materials",
                table: "deliveries",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_deliveries_reversed_by",
                schema: "materials",
                table: "deliveries",
                column: "reversed_by");

            migrationBuilder.AddForeignKey(
                name: "fk_deliveries_users_reversed_by",
                schema: "materials",
                table: "deliveries",
                column: "reversed_by",
                principalSchema: "core",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // The vocabularies grow a word each; a check is replaced, never narrowed.
            migrationBuilder.Sql("ALTER TABLE materials.deliveries DROP CONSTRAINT ck_deliveries_status");
            migrationBuilder.Sql("ALTER TABLE materials.deliveries ADD CONSTRAINT ck_deliveries_status CHECK (status IN ('recognizing', 'awaiting_foreman', 'awaiting_office', 'posted', 'rejected', 'unreadable', 'reversed'))");
            migrationBuilder.Sql("ALTER TABLE materials.deliveries DROP CONSTRAINT ck_deliveries_source");
            migrationBuilder.Sql("ALTER TABLE materials.deliveries ADD CONSTRAINT ck_deliveries_source CHECK (source IN ('invoice_ai', 'foreman_words', 'office_manual', 'foreman_form'))");
            migrationBuilder.Sql("ALTER TABLE materials.delivery_items DROP CONSTRAINT ck_delivery_items_status");
            migrationBuilder.Sql("ALTER TABLE materials.delivery_items ADD CONSTRAINT ck_delivery_items_status CHECK (status IN ('pending', 'posted', 'question', 'rejected', 'reversed'))");

            // A reversal is somebody's, with a reason; a price's source is one of the four or nothing.
            migrationBuilder.Sql("ALTER TABLE materials.deliveries ADD CONSTRAINT ck_deliveries_reversed CHECK (status <> 'reversed' OR (reversed_at IS NOT NULL AND reversed_by IS NOT NULL AND reverse_reason IS NOT NULL))");
            migrationBuilder.Sql("ALTER TABLE materials.delivery_items ADD CONSTRAINT ck_delivery_items_price_source CHECK (price_source IS NULL OR price_source IN ('document', 'plan', 'foreman', 'office'))");

            // The function's row type grows a column, which CREATE OR REPLACE refuses: dropped and made again, with
            // the comment that labels the new column.
            migrationBuilder.Sql($"DROP FUNCTION IF EXISTS {MaterialsReportFunctions.Receipts}(bigint[])");
            migrationBuilder.Sql(MaterialsReportFunctions.ReceiptsSql);
            migrationBuilder.Sql(MaterialsReportFunctions.CommentsSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql($"DROP FUNCTION IF EXISTS {MaterialsReportFunctions.Receipts}(bigint[])");
            migrationBuilder.Sql(MaterialsReportFunctions.ReceiptsSqlAsOfActs);
            migrationBuilder.Sql(MaterialsReportFunctions.CommentsSql);

            migrationBuilder.Sql("ALTER TABLE materials.delivery_items DROP CONSTRAINT ck_delivery_items_price_source");
            migrationBuilder.Sql("ALTER TABLE materials.deliveries DROP CONSTRAINT ck_deliveries_reversed");
            migrationBuilder.Sql("ALTER TABLE materials.delivery_items DROP CONSTRAINT ck_delivery_items_status");
            migrationBuilder.Sql("ALTER TABLE materials.delivery_items ADD CONSTRAINT ck_delivery_items_status CHECK (status IN ('pending', 'posted', 'question', 'rejected'))");
            migrationBuilder.Sql("ALTER TABLE materials.deliveries DROP CONSTRAINT ck_deliveries_source");
            migrationBuilder.Sql("ALTER TABLE materials.deliveries ADD CONSTRAINT ck_deliveries_source CHECK (source IN ('invoice_ai', 'foreman_words', 'office_manual'))");
            migrationBuilder.Sql("ALTER TABLE materials.deliveries DROP CONSTRAINT ck_deliveries_status");
            migrationBuilder.Sql("ALTER TABLE materials.deliveries ADD CONSTRAINT ck_deliveries_status CHECK (status IN ('recognizing', 'awaiting_foreman', 'awaiting_office', 'posted', 'rejected', 'unreadable'))");

            migrationBuilder.DropForeignKey(
                name: "fk_deliveries_users_reversed_by",
                schema: "materials",
                table: "deliveries");

            migrationBuilder.DropIndex(
                name: "ix_deliveries_reversed_by",
                schema: "materials",
                table: "deliveries");

            migrationBuilder.DropColumn(
                name: "reversed_by",
                schema: "materials",
                table: "deliveries");

            migrationBuilder.DropColumn(
                name: "reversed_at",
                schema: "materials",
                table: "deliveries");

            migrationBuilder.DropColumn(
                name: "reverse_reason",
                schema: "materials",
                table: "deliveries");

            migrationBuilder.DropColumn(
                name: "price_source",
                schema: "materials",
                table: "delivery_items");
        }
    }
}
