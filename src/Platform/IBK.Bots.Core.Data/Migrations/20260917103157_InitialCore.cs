using System;
using IBK.Bots.Core.Data.Migrations;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace IBK.Bots.Core.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialCore : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "core");

            migrationBuilder.CreateTable(
                name: "bots",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    tg_bot_id = table.Column<long>(type: "bigint", nullable: true),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bots", x => x.id);
                    table.CheckConstraint("ck_bots_code", "code ~ '^[a-z][a-z0-9-]*$'");
                });

            migrationBuilder.CreateTable(
                name: "modules",
                schema: "core",
                columns: table => new
                {
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    name_key = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    is_enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    is_hidden = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_modules", x => x.code);
                    table.CheckConstraint("ck_modules_code", "code ~ '^[a-z][a-z0-9-]*$'");
                });

            migrationBuilder.CreateTable(
                name: "bot_modules",
                schema: "core",
                columns: table => new
                {
                    bot_id = table.Column<long>(type: "bigint", nullable: false),
                    module_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bot_modules", x => new { x.bot_id, x.module_code });
                    table.ForeignKey(
                        name: "fk_bot_modules_bots_bot_id",
                        column: x => x.bot_id,
                        principalSchema: "core",
                        principalTable: "bots",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_bot_modules_modules_module_code",
                        column: x => x.module_code,
                        principalSchema: "core",
                        principalTable: "modules",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bot_modules_module_code",
                schema: "core",
                table: "bot_modules",
                column: "module_code");

            migrationBuilder.CreateIndex(
                name: "ix_bots_code",
                schema: "core",
                table: "bots",
                column: "code",
                unique: true);

            // No physical deletes of business data (SECURITY §2): the trigger guards the registry even against the owner role.
            // bot_modules is deliberately not guarded — the registry seeder synchronises it with the configured module list.
            migrationBuilder.Sql(ForbidDelete.CreateFunctionSql);
            migrationBuilder.ForbidDeleteOn("core", "modules");
            migrationBuilder.ForbidDeleteOn("core", "bots");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AllowDeleteOn("core", "bots");
            migrationBuilder.AllowDeleteOn("core", "modules");

            migrationBuilder.DropTable(
                name: "bot_modules",
                schema: "core");

            migrationBuilder.DropTable(
                name: "bots",
                schema: "core");

            migrationBuilder.DropTable(
                name: "modules",
                schema: "core");

            migrationBuilder.Sql($"DROP FUNCTION IF EXISTS core.{ForbidDelete.FunctionName}();");
        }
    }
}
