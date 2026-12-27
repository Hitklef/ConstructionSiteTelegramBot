using System;
using IBK.Bots.Core.Data.Migrations;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace IBK.Bots.Testing.Migrations
{
    /// <summary>
    /// The module-schema pattern of plan/09 §4, proved rather than described: schema <c>materials</c> with one table
    /// of its own and foreign keys into <c>core.users</c> and <c>core.objects</c> — which are <b>not</b> created here,
    /// because the module references them and does not own them (<c>CoreExternalEntities</c>).
    /// It belongs to the test assembly: it exists to prove the pattern, and part 15 writes the real materials schema.
    /// </summary>
    public partial class InitialProbe : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "materials");

            migrationBuilder.CreateTable(
                name: "notes",
                schema: "materials",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    object_id = table.Column<long>(type: "bigint", nullable: true),
                    text = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_notes", x => x.id);
                    table.ForeignKey(
                        name: "fk_notes_objects_object_id",
                        column: x => x.object_id,
                        principalSchema: "core",
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_notes_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_notes_object_id",
                schema: "materials",
                table: "notes",
                column: "object_id");

            migrationBuilder.CreateIndex(
                name: "ix_notes_user_id",
                schema: "materials",
                table: "notes",
                column: "user_id");

            // SECURITY §2 (part 24): every business table of a module schema refuses DELETE; the verifier checks it at start.
            migrationBuilder.ForbidDeleteOnAllTables("materials", ProbeDbContext.DeletableTables);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "notes",
                schema: "materials");
        }
    }
}
