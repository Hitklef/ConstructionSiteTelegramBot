using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace IBK.Bots.Core.Data.Migrations
{
    /// <summary>
    /// <c>approvals</c> and <c>approval_events</c> (DB_SCHEMA §1.5, plan/25). Both are business tables and both carry
    /// the delete guard: "who approved this?" is a question that arrives months later holding an invoice, and the
    /// answer has to still be here. A withdrawn approval is the status <c>cancelled</c>, never a missing row.
    /// </summary>
    public partial class Approvals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "approvals",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    module_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    kind = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    subject_type = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    subject_id = table.Column<long>(type: "bigint", nullable: false),
                    object_id = table.Column<long>(type: "bigint", nullable: true),
                    requested_by = table.Column<long>(type: "bigint", nullable: false),
                    assigned_role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    assigned_user_id = table.Column<long>(type: "bigint", nullable: true),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    decided_by = table.Column<long>(type: "bigint", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    decision = table.Column<string>(type: "jsonb", nullable: true),
                    comment = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    correlation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    card_message_refs = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_approvals", x => x.id);
                    table.ForeignKey(
                        name: "fk_approvals_modules_module_code",
                        column: x => x.module_code,
                        principalSchema: "core",
                        principalTable: "modules",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_approvals_objects_object_id",
                        column: x => x.object_id,
                        principalSchema: "core",
                        principalTable: "objects",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_approvals_roles_assigned_role",
                        column: x => x.assigned_role,
                        principalSchema: "core",
                        principalTable: "roles",
                        principalColumn: "code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_approvals_users_assigned_user_id",
                        column: x => x.assigned_user_id,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_approvals_users_decided_by",
                        column: x => x.decided_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_approvals_users_requested_by",
                        column: x => x.requested_by,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "approval_events",
                schema: "core",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    approval_id = table.Column<long>(type: "bigint", nullable: false),
                    at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                    actor_user_id = table.Column<long>(type: "bigint", nullable: true),
                    action = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    details = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_approval_events", x => x.id);
                    table.ForeignKey(
                        name: "fk_approval_events_approvals_approval_id",
                        column: x => x.approval_id,
                        principalSchema: "core",
                        principalTable: "approvals",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_approval_events_users_actor_user_id",
                        column: x => x.actor_user_id,
                        principalSchema: "core",
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_approval_events_actor_user_id",
                schema: "core",
                table: "approval_events",
                column: "actor_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_approval_events_approval_id_at",
                schema: "core",
                table: "approval_events",
                columns: new[] { "approval_id", "at" });

            migrationBuilder.CreateIndex(
                name: "ix_approvals_assigned_role_status_created_at",
                schema: "core",
                table: "approvals",
                columns: new[] { "assigned_role", "status", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_approvals_assigned_user_id",
                schema: "core",
                table: "approvals",
                column: "assigned_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_approvals_decided_by",
                schema: "core",
                table: "approvals",
                column: "decided_by");

            migrationBuilder.CreateIndex(
                name: "ix_approvals_module_code_subject_type_subject_id",
                schema: "core",
                table: "approvals",
                columns: new[] { "module_code", "subject_type", "subject_id" });

            migrationBuilder.CreateIndex(
                name: "ix_approvals_object_id",
                schema: "core",
                table: "approvals",
                column: "object_id");

            migrationBuilder.CreateIndex(
                name: "ix_approvals_requested_by",
                schema: "core",
                table: "approvals",
                column: "requested_by");

            migrationBuilder.ForbidDeleteOn("core", "approvals");
            migrationBuilder.ForbidDeleteOn("core", "approval_events");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AllowDeleteOn("core", "approval_events");
            migrationBuilder.AllowDeleteOn("core", "approvals");

            migrationBuilder.DropTable(
                name: "approval_events",
                schema: "core");

            migrationBuilder.DropTable(
                name: "approvals",
                schema: "core");
        }
    }
}
