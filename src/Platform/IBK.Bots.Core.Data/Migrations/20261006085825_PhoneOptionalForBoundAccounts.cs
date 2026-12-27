using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IBK.Bots.Core.Data.Migrations
{
    /// <summary>
    /// A person added from Telegram's own picker (the admin panel's 📇, 2026-10-06) arrives with their account and
    /// no phone: Telegram gives a bot nobody's number but the sender's own. The phone becomes optional, unique where
    /// present, and a check keeps the one rule that matters — every person has an identity to be found by, a phone
    /// or an account. Expand-only: the column keeps what it holds, the index is re-created with a filter, and the
    /// check holds for every existing row (each has a phone).
    /// </summary>
    public partial class PhoneOptionalForBoundAccounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            ArgumentNullException.ThrowIfNull(migrationBuilder);

            migrationBuilder.DropIndex(
                name: "ix_users_phone",
                schema: "core",
                table: "users");

            migrationBuilder.AlterColumn<string>(
                name: "phone",
                schema: "core",
                table: "users",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(20)",
                oldMaxLength: 20);

            migrationBuilder.CreateIndex(
                name: "ix_users_phone",
                schema: "core",
                table: "users",
                column: "phone",
                unique: true,
                filter: "phone IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_users_identity",
                schema: "core",
                table: "users",
                sql: "phone IS NOT NULL OR tg_user_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            ArgumentNullException.ThrowIfNull(migrationBuilder);

            migrationBuilder.DropIndex(
                name: "ix_users_phone",
                schema: "core",
                table: "users");

            migrationBuilder.DropCheckConstraint(
                name: "ck_users_identity",
                schema: "core",
                table: "users");

            migrationBuilder.AlterColumn<string>(
                name: "phone",
                schema: "core",
                table: "users",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(20)",
                oldMaxLength: 20,
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_users_phone",
                schema: "core",
                table: "users",
                column: "phone",
                unique: true);
        }
    }
}
