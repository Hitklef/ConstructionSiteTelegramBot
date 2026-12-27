using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;

namespace IBK.Bots.Core.MasterData;

/// <summary>
/// One key of the runtime settings tier as the code declares it (plan/05 §4). The seeder inserts missing keys on every
/// start and never touches a value an admin has changed, so a deployment adds keys without overwriting decisions.
/// </summary>
/// <param name="Key">Dotted key (<c>confirm.staffing</c>).</param>
/// <param name="ValueType">One of <see cref="SettingValueTypes"/>.</param>
/// <param name="DefaultValue">The seeded value in invariant text form; <see langword="null"/> means "not set".</param>
/// <param name="IsScoped">Whether per-object and per-user overrides are allowed.</param>
/// <param name="ModuleCode">The module the key belongs to, or <see langword="null"/> for platform keys.</param>
public sealed record SettingDefinition(
    string Key,
    string ValueType,
    string? DefaultValue,
    bool IsScoped = false,
    string? ModuleCode = null)
{
    /// <summary>Resource key of the admin-facing description (part 18 renders it).</summary>
    public string DescriptionKey => $"setting.{Key}.description";
}

/// <summary>
/// The single list of runtime settings (plan/05 §4): every later part appends its keys here in the same commit that
/// uses them, so one file answers "what can an admin change?". Developer settings stay in <c>appsettings</c>, and
/// anything that must not change without a restart never appears here (ARCHITECTURE §4).
/// </summary>
public static class SettingsCatalogue
{
    /// <summary>The monitoring group id; seeded from <c>Bots:Instances:&lt;name&gt;:MonitoringChatId</c> (DB_SCHEMA §7).</summary>
    public const string MonitoringChatId = "monitoring.chat_id";

    public static IReadOnlyList<SettingDefinition> All { get; } =
    [
        // Conversation (07, 08)
        new("draft.idle_minutes", SettingValueTypes.WholeNumber, "30"),
        new("clarification.reminder_minutes", SettingValueTypes.WholeNumber, "10"),
        new("objects.per_page", SettingValueTypes.WholeNumber, "10"),
        new("admin.contact_user_ids", SettingValueTypes.Json, "[]"),

        // Confirmation policies (08, 14-16): scoped, so an object or a person can be exempted
        new("confirm.expense_text", SettingValueTypes.Bool, "true", IsScoped: true),
        new("confirm.expense_photo", SettingValueTypes.Bool, "true", IsScoped: true),
        new("confirm.staffing", SettingValueTypes.Bool, "true", IsScoped: true),
        new("confirm.request", SettingValueTypes.Bool, "true", IsScoped: true),
        new("confirm.invoice", SettingValueTypes.Bool, "true", IsScoped: true),

        // Module access (18): foreman overrides object
        new("access.module.expenses", SettingValueTypes.Bool, "true", IsScoped: true),
        new("access.module.staffing", SettingValueTypes.Bool, "true", IsScoped: true),
        new("access.module.materials", SettingValueTypes.Bool, "true", IsScoped: true),

        // Expenses (13-14)
        new("expenses.auto_write_confidence", SettingValueTypes.Numeric, "0.80", ModuleCode: ModuleCodes.Expenses),
        new("expenses.confirmation_margin", SettingValueTypes.Numeric, "0.05", ModuleCode: ModuleCodes.Expenses),
        new("expenses.confirm_above_amount_kop", SettingValueTypes.WholeNumber, "5000000", ModuleCode: ModuleCodes.Expenses),
        new("expenses.total_mismatch_percent", SettingValueTypes.Numeric, "1", ModuleCode: ModuleCodes.Expenses),
        new("expenses.cancel_window_minutes", SettingValueTypes.WholeNumber, "60", IsScoped: true, ModuleCode: ModuleCodes.Expenses),
        new("receipt.duplicate_window_days", SettingValueTypes.WholeNumber, "60", ModuleCode: ModuleCodes.Expenses),

        // Staffing (15)
        new("staffing.max_backdate_days", SettingValueTypes.WholeNumber, "2", IsScoped: true, ModuleCode: ModuleCodes.Staffing),
        new("staffing.cancel_window_minutes", SettingValueTypes.WholeNumber, "60", IsScoped: true, ModuleCode: ModuleCodes.Staffing),

        // Materials and office (16-17)
        new("materials.allow_unrequested", SettingValueTypes.Bool, "true", IsScoped: true, ModuleCode: ModuleCodes.Materials),
        new("materials.match_threshold", SettingValueTypes.Numeric, "0.85", ModuleCode: ModuleCodes.Materials),
        new("materials.invoice_max_pages", SettingValueTypes.Numeric, "10", ModuleCode: ModuleCodes.Materials),
        new("materials.foreman_sees_prices", SettingValueTypes.Bool, "true", ModuleCode: ModuleCodes.Materials),
        new("materials.request_limit_kop", SettingValueTypes.WholeNumber, "0", IsScoped: true, ModuleCode: ModuleCodes.Materials),
        new("office.auto_post", SettingValueTypes.Bool, "false", ModuleCode: ModuleCodes.Office),
        new("office.allow_post_without_price", SettingValueTypes.Bool, "false", ModuleCode: ModuleCodes.Office),

        // Dispatcher and limits (07, 24)
        new("module.max_handlers", SettingValueTypes.WholeNumber, "8"),
        new("module.max_heavy_ops", SettingValueTypes.WholeNumber, "2"),
        new("dispatcher.max_handlers_total", SettingValueTypes.WholeNumber, "32"),
        new("flood.updates_per_10s", SettingValueTypes.WholeNumber, "20"),
        new("flood.photos_per_minute", SettingValueTypes.WholeNumber, "5"),
        new("flood.pending_heavy_per_user", SettingValueTypes.WholeNumber, "3"),
        new("limits.photo_max_mb", SettingValueTypes.WholeNumber, "12"),
        new("limits.photo_max_megapixels", SettingValueTypes.WholeNumber, "30"),
        new("limits.document_max_mb", SettingValueTypes.WholeNumber, "5"),
        new("limits.xlsx_max_rows", SettingValueTypes.WholeNumber, "10000"),

        // Notifications (23)
        new("notify.progress_after_seconds", SettingValueTypes.WholeNumber, "45"),
        new("notify.coalesce_seconds", SettingValueTypes.WholeNumber, "60"),
        new("notify.daily_summary", SettingValueTypes.Bool, "false", IsScoped: true),
        new("notify.daily_summary_time", SettingValueTypes.Time, "18:00"),
        new("notify.admin_direct_errors", SettingValueTypes.Bool, "false"),

        // Approvals (25)
        new("approvals.stale_hours", SettingValueTypes.WholeNumber, "24"),
        new("approvals.role_chat.office", SettingValueTypes.Text, null),

        // Files and storage (12)
        new("files.buffer_keep_days", SettingValueTypes.WholeNumber, "7"),
        new("storage.min_free_mb_for_photos", SettingValueTypes.WholeNumber, "500"),

        // Logging, retention and monitoring (06, 10)
        new("log.retention_days", SettingValueTypes.WholeNumber, "180"),
        new("tg_updates.retention_days", SettingValueTypes.WholeNumber, "7"),
        new("jobs.retention_days", SettingValueTypes.WholeNumber, "30"),
        new("jobs.max_parallel", SettingValueTypes.WholeNumber, "4"),
        new("notifications.retention_days", SettingValueTypes.WholeNumber, "30"),
        new(MonitoringChatId, SettingValueTypes.WholeNumber, null),
        new("monitoring.level", SettingValueTypes.Text, "standard"),
        new("monitoring.digest_time", SettingValueTypes.Time, "20:00"),

        // AI budgets (11): 0 = accounting only, no cap
        new("ai.budget_usd.global", SettingValueTypes.Numeric, "0"),
        new("ai.budget_usd.expenses", SettingValueTypes.Numeric, "0", ModuleCode: ModuleCodes.Expenses),
        new("ai.budget_usd.materials", SettingValueTypes.Numeric, "0", ModuleCode: ModuleCodes.Materials),
    ];

    private static readonly Dictionary<string, SettingDefinition> ByKey =
        All.ToDictionary(static definition => definition.Key, StringComparer.Ordinal);

    public static SettingDefinition? Find(string key) => ByKey.GetValueOrDefault(key);

    public static bool IsKnown(string key) => ByKey.ContainsKey(key);
}
