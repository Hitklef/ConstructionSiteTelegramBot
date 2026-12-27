using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace IBK.Bots.Core.Data.Migrations
{
    /// <summary>
    /// <c>core.invites</c> (DB_SCHEMA §1.2, plan/18 §4): the single-use join links an administrator hands to somebody
    /// who has never started the bot. The row outlives the link — a spent invitation is how a foreman's card answers
    /// "запрошено dd.MM" and "приєднався dd.MM" — so deletes are forbidden here like everywhere else that holds a
    /// fact about a person.
    /// </summary>
    public partial class Invites : Migration
    {
        /// <summary>What the database refuses whatever asks it (SECURITY §1: the rules live where the data does).</summary>
        private static IReadOnlyList<(string Name, string Check)> Checks { get; } =
        [
            ("ck_invites_code", "length(code) >= 8"),
            ("ck_invites_window", "expires_at > created_at"),
            ("ck_invites_used", "used_at IS NULL OR used_at >= created_at"),
        ];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            ArgumentNullException.ThrowIfNull(migrationBuilder);

            migrationBuilder.CreateTable(
                name: "invites",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    user_id = table.Column<long>(type: "bigint", nullable: false),
                    created_by = table.Column<long>(type: "bigint", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    used_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_invites", x => x.id);
                    table.ForeignKey(
                        name: "fk_invites_users_created_by",
                        column: x => x.created_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_invites_users_user_id",
                        column: x => x.user_id,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_invites_code",
                schema: "core",
                table: "invites",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_invites_created_by",
                schema: "core",
                table: "invites",
                column: "created_by");

            migrationBuilder.CreateIndex(
                name: "ix_invites_user_id_used_at",
                schema: "core",
                table: "invites",
                columns: new[] { "user_id", "used_at" });

            foreach ((string name, string check) in Checks)
            {
                migrationBuilder.Sql($"ALTER TABLE core.invites ADD CONSTRAINT {name} CHECK ({check});");
            }

            migrationBuilder.ForbidDeleteOn("core", "invites");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            ArgumentNullException.ThrowIfNull(migrationBuilder);
            migrationBuilder.DropTable(
                name: "invites",
                schema: "core");
        }
    }
}
