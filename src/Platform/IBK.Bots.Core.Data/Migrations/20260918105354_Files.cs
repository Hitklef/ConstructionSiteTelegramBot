using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace IBK.Bots.Core.Data.Migrations
{
    /// <summary>
    /// <c>files</c> (DB_SCHEMA §1.7, plan/12): every binary the platform received or made, where its copies are and
    /// what it is called on Drive. A row outlives both copies, so it carries the delete guard; the two CHECKs keep the
    /// vocabulary of <c>kind</c> and <c>upload_status</c> to what the code knows.
    /// </summary>
    public partial class Files : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "files",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    module_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    object_id = table.Column<long>(type: "bigint", nullable: true),
                    kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    tg_file_id = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    tg_file_unique_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    mime = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    bytes = table.Column<long>(type: "bigint", nullable: false),
                    local_path = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    drive_file_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    drive_url = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    upload_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    uploaded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    subject_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    subject_id = table.Column<long>(type: "bigint", nullable: true),
                    subject_label = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    page_no = table.Column<int>(type: "integer", nullable: false),
                    file_date = table.Column<DateOnly>(type: "date", nullable: false),
                    created_by = table.Column<long>(type: "bigint", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_files", x => x.id);
                    table.ForeignKey(
                        name: "fk_files_modules_module_code",
                        column: x => x.module_code,
                        principalSchema: "core",
                        principalTable: "modules",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_files_objects_object_id",
                        column: x => x.object_id,
                        principalSchema: "core",
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_files_users_created_by",
                        column: x => x.created_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_files_created_by",
                schema: "core",
                table: "files",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ix_files_module_code",
                schema: "core",
                table: "files",
                column: "module_code");

            migrationBuilder.CreateIndex(
                name: "ix_files_object_id",
                schema: "core",
                table: "files",
                column: "object_id");

            migrationBuilder.CreateIndex(
                name: "ix_files_subject_type_subject_id",
                schema: "core",
                table: "files",
                columns: new[] { "subject_type", "subject_id" });

            migrationBuilder.CreateIndex(
                name: "ix_files_tg_file_unique_id",
                schema: "core",
                table: "files",
                column: "tg_file_unique_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_files_upload_status_created_at",
                schema: "core",
                table: "files",
                columns: new[] { "upload_status", "created_at" });

            migrationBuilder.Sql("""
                ALTER TABLE core.files ADD CONSTRAINT ck_files_kind
                    CHECK (kind IN ('photo', 'document', 'report_pdf', 'report_xlsx', 'backup'));
                ALTER TABLE core.files ADD CONSTRAINT ck_files_upload_status
                    CHECK (upload_status IN ('buffered', 'uploaded', 'failed'));
                """);
            migrationBuilder.ForbidDeleteOn("core", "files");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AllowDeleteOn("core", "files");
            migrationBuilder.DropTable(
                name: "files",
                schema: "core");
        }
    }
}
