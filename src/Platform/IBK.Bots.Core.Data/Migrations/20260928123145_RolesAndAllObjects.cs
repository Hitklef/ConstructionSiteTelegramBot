using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IBK.Bots.Core.Data.Migrations
{
    /// <summary>
    /// The owner's decision of 2026-09-28 (plan/18 §1): a person holds several roles, set from the admin panel, and may
    /// work on every object without an assignment to each. <c>core.users.all_objects</c> says the second; the first
    /// needs a way to take a role away from a table that forbids deleting, so a role row is revoked instead — with the
    /// moment and the administrator, beside who granted it. Only additions: a column with a default, two nullable
    /// columns, their key and index, one CHECK that every existing row passes (the bot that runs during the deployment
    /// reads none of them).
    /// </summary>
    public partial class RolesAndAllObjects : Migration
    {
        /// <summary>A revocation has a moment; who did it may be nobody (a seeder, SQL), when it was never somebody.</summary>
        internal const string RevokedCheck = "revoked_by IS NULL OR revoked_at IS NOT NULL";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            ArgumentNullException.ThrowIfNull(migrationBuilder);

            migrationBuilder.AddColumn<bool>(
                name: "all_objects",
                schema: "core",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "revoked_at",
                schema: "core",
                table: "user_roles",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "revoked_by",
                schema: "core",
                table: "user_roles",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_user_roles_revoked_by",
                schema: "core",
                table: "user_roles",
                column: "revoked_by");

            migrationBuilder.AddForeignKey(
                name: "fk_user_roles_users_revoked_by",
                schema: "core",
                table: "user_roles",
                column: "revoked_by",
                principalSchema: "core",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql($"ALTER TABLE core.user_roles ADD CONSTRAINT ck_user_roles_revoked CHECK ({RevokedCheck});");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            ArgumentNullException.ThrowIfNull(migrationBuilder);

            migrationBuilder.Sql("ALTER TABLE core.user_roles DROP CONSTRAINT IF EXISTS ck_user_roles_revoked;");

            migrationBuilder.DropForeignKey(
                name: "fk_user_roles_users_revoked_by",
                schema: "core",
                table: "user_roles");

            migrationBuilder.DropIndex(
                name: "ix_user_roles_revoked_by",
                schema: "core",
                table: "user_roles");

            migrationBuilder.DropColumn(
                name: "all_objects",
                schema: "core",
                table: "users");

            migrationBuilder.DropColumn(
                name: "revoked_at",
                schema: "core",
                table: "user_roles");

            migrationBuilder.DropColumn(
                name: "revoked_by",
                schema: "core",
                table: "user_roles");
        }
    }
}
