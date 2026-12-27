using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IBK.Bots.Core.Data.Migrations
{
    /// <summary>
    /// <c>core.dialog_drafts</c> (DB_SCHEMA §1.4): one row per chat while something is unfinished. Purge-only like
    /// the transport tables — a draft is the middle of a sentence, not a record — so it carries no forbid-delete
    /// trigger and the application may delete in it (<c>CoreDbContext.DeletableTables</c>).
    /// </summary>
    public partial class Conversation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "dialog_drafts",
                schema: "core",
                columns: table => new
                {
                    bot_id = table.Column<long>(type: "bigint", nullable: false),
                    chat_id = table.Column<long>(type: "bigint", nullable: false),
                    user_id = table.Column<long>(type: "bigint", nullable: true),
                    module_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    flow_code = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    step_code = table.Column<string>(type: "character varying(48)", maxLength: 48, nullable: false),
                    draft = table.Column<string>(type: "jsonb", nullable: false),
                    stack = table.Column<string>(type: "jsonb", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    pending_question = table.Column<string>(type: "jsonb", nullable: true),
                    screen_message_id = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_dialog_drafts", x => new { x.bot_id, x.chat_id });
                    table.ForeignKey(
                        name: "fk_dialog_drafts_bots_bot_id",
                        column: x => x.bot_id,
                        principalSchema: "core",
                        principalTable: "bots",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_dialog_drafts_modules_module_code",
                        column: x => x.module_code,
                        principalSchema: "core",
                        principalTable: "modules",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_dialog_drafts_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_dialog_drafts_expires_at",
                schema: "core",
                table: "dialog_drafts",
                column: "expires_at");

            migrationBuilder.CreateIndex(
                name: "ix_dialog_drafts_module_code",
                schema: "core",
                table: "dialog_drafts",
                column: "module_code");

            migrationBuilder.CreateIndex(
                name: "ix_dialog_drafts_user_id",
                schema: "core",
                table: "dialog_drafts",
                column: "user_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "dialog_drafts",
                schema: "core");
        }
    }
}
