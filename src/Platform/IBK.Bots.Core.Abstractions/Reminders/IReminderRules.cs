namespace IBK.Bots.Core.Abstractions.Reminders;

/// <summary>Whether a rule is about one person or about everybody on one construction object.</summary>
public static class ReminderScopes
{
    public const string ObjectScope = "object";

    public const string UserScope = "user";

    public static bool IsKnown(string? scope) =>
        scope is ObjectScope or UserScope;
}

/// <summary>A rule's life: an admin pauses it, resumes it, or "deletes" it — rows are never removed (SECURITY §2).</summary>
public static class ReminderStatuses
{
    public const string Active = "active";

    public const string Paused = "paused";

    public const string Deleted = "deleted";

    public static bool IsKnown(string? status) =>
        status is Active or Paused or Deleted;
}

/// <summary>What happened to one person on one day for one rule (DB_SCHEMA §1.6).</summary>
public static class ReminderOutcomes
{
    public const string Sent = "sent";

    /// <summary>They had already done the thing, and <c>only_if_missing</c> said not to nag.</summary>
    public const string SkippedDone = "skipped_done";

    /// <summary>They are not active any more, or not assigned to the object today.</summary>
    public const string SkippedInactive = "skipped_inactive";
}

/// <summary>
/// One reminder rule as an admin sees it (DB_SCHEMA §1.6, plan/10 §4). The time is local (Kyiv) because that is what
/// an admin types and what a foreman experiences; everything stored is UTC, and the evaluator is the only thing that
/// has to know the difference.
/// </summary>
/// <param name="Id">Row id.</param>
/// <param name="ModuleCode">Whose reminder it is.</param>
/// <param name="Kind">The <c>IReminderKind</c> that decides whether anything is missing.</param>
/// <param name="ScopeType">object or user.</param>
/// <param name="ScopeId">The object or the person.</param>
/// <param name="TimeLocal">When it fires, Kyiv time.</param>
/// <param name="DaysOfWeek">Which days, Monday = 1 … Sunday = 7; empty means every day.</param>
/// <param name="OnlyIfMissing">Whether to check first — the difference between a reminder and a nag.</param>
/// <param name="Status">active / paused / deleted.</param>
public sealed record ReminderRule(
    long Id,
    string ModuleCode,
    string Kind,
    string ScopeType,
    long ScopeId,
    TimeOnly TimeLocal,
    IReadOnlyList<int> DaysOfWeek,
    bool OnlyIfMissing,
    string Status)
{
    /// <summary>Whether this rule fires on this weekday at all.</summary>
    public bool Covers(DayOfWeek day) =>
        DaysOfWeek.Count == 0 || DaysOfWeek.Contains(day == DayOfWeek.Sunday ? 7 : (int)day);
}

/// <summary>A rule an admin is about to create; the id and the audit come back from the platform.</summary>
public sealed record NewReminderRule(
    string ModuleCode,
    string Kind,
    string ScopeType,
    long ScopeId,
    TimeOnly TimeLocal,
    IReadOnlyList<int>? DaysOfWeek = null,
    bool OnlyIfMissing = true);

/// <summary>How many times a rule has actually reminded anybody — what an admin screen shows beside it.</summary>
/// <param name="RuleId">The rule.</param>
/// <param name="Sent">Reminders delivered.</param>
/// <param name="SkippedDone">Times somebody had already done the thing.</param>
/// <param name="LastSentAt">The most recent delivery, or <see langword="null"/> when it has never fired.</param>
public sealed record ReminderStatistics(long RuleId, int Sent, int SkippedDone, DateTimeOffset? LastSentAt);

/// <summary>What a rule can be refused for; the admin screen of part 18 turns each into one line.</summary>
public static class ReminderErrors
{
    public const string RuleNotFound = "reminders.not_found";

    /// <summary>No module in this binary answers to that kind.</summary>
    public const string KindUnknown = "reminders.kind_unknown";

    public const string ScopeUnknown = "reminders.scope_unknown";

    /// <summary>The object or the person the rule points at does not exist.</summary>
    public const string ScopeNotFound = "reminders.scope_not_found";

    public const string StatusUnknown = "reminders.status_unknown";

    /// <summary>A day outside 1-7, which would have made a rule that never fires.</summary>
    public const string DaysInvalid = "reminders.days_invalid";
}

/// <summary>
/// The write side of the reminder rules (plan/10 §4): what the admin module of part 18 builds its screens on, and
/// what nothing else in the platform touches. The default is no rules at all — a bot that starts reminding people
/// because somebody deployed it would be a bot people mute.
/// </summary>
public interface IReminderRules
{
    Task<Result<ReminderRule>> CreateAsync(NewReminderRule rule, long? actorUserId, CancellationToken cancellationToken = default);

    /// <summary>Pauses, resumes, or deletes-as-status; every change is audited.</summary>
    Task<Result<ReminderRule>> SetStatusAsync(long ruleId, string status, long? actorUserId, CancellationToken cancellationToken = default);

    /// <summary>Every rule that is not deleted, newest first; <paramref name="moduleCode"/> narrows it.</summary>
    Task<IReadOnlyList<ReminderRule>> ListAsync(string? moduleCode = null, CancellationToken cancellationToken = default);

    Task<ReminderStatistics> StatisticsAsync(long ruleId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Where a button drops somebody into a conversation (plan/10 §4): the flow to start and what is already known, so
/// that "👷 Подати зараз" opens today's report on the right object instead of asking again.
/// </summary>
/// <param name="FlowCode">The flow to start.</param>
/// <param name="ObjectId">The object to fill in, when the button knows it.</param>
/// <param name="Values">Anything else to put in the draft, by the flow's own names.</param>
public sealed record FlowStart(string FlowCode, long? ObjectId = null, IReadOnlyDictionary<string, string>? Values = null);
