using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IBK.Bots.Core.Data.Migrations
{
    /// <summary>
    /// The constraints audit of part 24 (SECURITY §2 "integrity in the schema, not only in code"): every column that
    /// holds a word from a fixed vocabulary gets the CHECK that spells the vocabulary out, every number that cannot be
    /// negative says so, and the two business tables that had no forbid-delete trigger — <c>counters</c> (a number the
    /// business counts with) and <c>user_module_state</c> (a person's place in a module) — get it. Nothing here changes
    /// the model; it makes the database refuse what the code already never writes.
    /// </summary>
    public partial class Hardening : Migration
    {
        /// <summary>Table, constraint, expression — one row per CHECK, so the Down mirrors the Up without a second list.</summary>
        internal static readonly (string Table, string Name, string Check)[] Checks =
        [
            ("approvals", "ck_approvals_status", "status IN ('pending', 'approved', 'corrected', 'rejected', 'expired', 'cancelled')"),
            ("approval_events", "ck_approval_events_action", "action IN ('requested', 'decided', 'cancelled', 'refreshed')"),
            ("notifications", "ck_notifications_status", "status IN ('pending', 'sent', 'skipped', 'skipped_blocked', 'error')"),
            ("notifications", "ck_notifications_attempts", "attempts >= 0"),
            ("scheduled_jobs", "ck_scheduled_jobs_status", "status IN ('scheduled', 'running', 'done', 'error', 'cancelled')"),
            ("scheduled_jobs", "ck_scheduled_jobs_attempts", "attempts >= 0 AND max_attempts >= 1"),
            ("job_runs", "ck_job_runs_outcome", "outcome IN ('done', 'error')"),
            ("job_runs", "ck_job_runs_attempt", "attempt >= 1 AND (duration_ms IS NULL OR duration_ms >= 0)"),
            ("reminder_rules", "ck_reminder_rules_status", "status IN ('active', 'paused', 'deleted')"),
            ("reminder_rules", "ck_reminder_rules_scope_type", "scope_type IN ('object', 'user')"),
            ("reminder_deliveries", "ck_reminder_deliveries_outcome", "outcome IN ('sent', 'skipped_done', 'skipped_inactive')"),
            ("tg_updates", "ck_tg_updates_duration", "duration_ms IS NULL OR duration_ms >= 0"),
            ("ai_runs", "ck_ai_runs_numbers", "input_tokens >= 0 AND output_tokens >= 0 AND cost_usd >= 0 AND duration_ms >= 0"),
            ("ai_runs", "ck_ai_runs_prompt_version", "prompt_version >= 1"),
            ("files", "ck_files_numbers", "bytes >= 0 AND page_no >= 0"),
            ("files", "ck_files_uploaded", "upload_status <> 'uploaded' OR (drive_file_id IS NOT NULL AND uploaded_at IS NOT NULL)"),
            ("setting_overrides", "ck_setting_overrides_scope_id", "scope_id > 0"),
        ];

        /// <summary>The two business tables the earlier parts left without the trigger.</summary>
        internal static readonly string[] NewlyProtected = ["counters", "user_module_state"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach ((string table, string name, string check) in Checks)
            {
                migrationBuilder.Sql($"ALTER TABLE core.{table} ADD CONSTRAINT {name} CHECK ({check});");
            }

            foreach (string table in NewlyProtected)
            {
                migrationBuilder.ForbidDeleteOn("core", table);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (string table in NewlyProtected)
            {
                migrationBuilder.AllowDeleteOn("core", table);
            }

            foreach ((string table, string name, _) in Checks)
            {
                migrationBuilder.Sql($"ALTER TABLE core.{table} DROP CONSTRAINT IF EXISTS {name};");
            }
        }
    }
}
