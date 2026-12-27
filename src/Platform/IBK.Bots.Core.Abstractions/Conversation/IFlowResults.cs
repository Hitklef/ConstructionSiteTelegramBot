namespace IBK.Bots.Core.Abstractions.Conversation;

/// <summary>
/// The one vocabulary of "where is my submission" (NOTIFICATIONS §2). A module keeps whatever detailed statuses it
/// needs internally and maps them onto these for anything a person reads, so that a foreman learns the icons once and
/// they mean the same in every module.
/// </summary>
public static class ProcessingStates
{
    /// <summary>Accepted, not started yet.</summary>
    public const string Received = "received";

    public const string Processing = "processing";

    /// <summary>Waiting for the person: confirm, clarify, correct.</summary>
    public const string NeedsYou = "needs_you";

    public const string AwaitingOffice = "awaiting_office";

    /// <summary>A long process is under way (approved, ordered, partly delivered).</summary>
    public const string InProgress = "in_progress";

    public const string Done = "done";

    /// <summary>A person said no, with a reason.</summary>
    public const string Rejected = "rejected";

    /// <summary>It could not be done for a technical reason; carries an incident code.</summary>
    public const string Failed = "failed";

    public const string Cancelled = "cancelled";

    public static IReadOnlyList<string> All { get; } =
        [Received, Processing, NeedsYou, AwaitingOffice, InProgress, Done, Rejected, Failed, Cancelled];

    public static bool IsKnown(string? state) => state is not null && All.Contains(state, StringComparer.Ordinal);

    /// <summary>The icon a person sees in front of every message about this state (NOTIFICATIONS §2).</summary>
    public static string Icon(string state) => state switch
    {
        Received => "⏳",
        Processing => "🔄",
        NeedsYou => "❓",
        AwaitingOffice => "📥",
        InProgress => "🚚",
        Done => "✅",
        Rejected => "❌",
        Failed => "⚠️",
        Cancelled => "↩️",
        _ => "•",
    };
}

/// <summary>One thing a person submitted today, as their module describes it (NOTIFICATIONS §2).</summary>
/// <param name="SubjectType">What it is (<c>submission</c>, <c>report</c>, <c>request</c>).</param>
/// <param name="SubjectId">Its id inside the module.</param>
/// <param name="State">One of <see cref="ProcessingStates"/>.</param>
/// <param name="Summary">One line, already in the person's language.</param>
/// <param name="At">When it last changed.</param>
/// <param name="Actions">What the person can still do about it.</param>
public sealed record ProcessingItem(
    string SubjectType,
    long SubjectId,
    string State,
    string Summary,
    DateTimeOffset At,
    IReadOnlyList<ScreenButton>? Actions = null);

/// <summary>
/// How a module answers "what did I send today?" (NOTIFICATIONS §2). One provider serves both the "my records"
/// component and the daily digest of part 23, so a state can never read differently in the two places.
/// </summary>
public interface IProcessingStatusProvider
{
    string ModuleCode { get; }

    /// <summary>This person's items for the given local day, newest first.</summary>
    Task<IReadOnlyList<ProcessingItem>> TodayAsync(long userId, DateOnly day, string language, CancellationToken cancellationToken = default);
}

/// <summary>
/// How work that outlived the conversation reaches the person (UI_KIT §7). A flow or a job reports a result and Core
/// renders it: editing the card that is still on screen when the result answers it, otherwise as a new message.
/// The implementation is <c>UserNotifier</c> (part 23), which applies the notification rules of NOTIFICATIONS §3.
/// </summary>
public interface IFlowResults
{
    /// <summary>Tells one person what became of something they submitted.</summary>
    Task ReportAsync(FlowResultTarget target, FlowResult result, CancellationToken cancellationToken = default);
}

/// <summary>Who a result is for and what it answers.</summary>
/// <param name="Bot">The bot instance to send with.</param>
/// <param name="ChatId">Their chat.</param>
/// <param name="UserId">The person, when they are known.</param>
/// <param name="Language">Their language.</param>
/// <param name="ModuleCode">Which module the result comes from; decides the emoji and the limits.</param>
/// <param name="EditMessageId">The card still on screen that this result answers; <see langword="null"/> to send anew.</param>
public sealed record FlowResultTarget(
    string Bot,
    long ChatId,
    long? UserId,
    string Language,
    string ModuleCode,
    int? EditMessageId = null);

/// <summary>
/// Clearing a stuck conversation (plan/08 §4). The admin screen of part 18 calls it; it exists here because only the
/// engine knows what a draft is and what has to be sent afterwards.
/// </summary>
public interface IDraftAdministration
{
    /// <summary>Drops the draft of one chat and shows the main menu with a note. <see langword="false"/> when there was none.</summary>
    Task<bool> ResetAsync(string bot, long chatId, CancellationToken cancellationToken = default);

    /// <summary>
    /// What one chat is in the middle of, read-only (2026-10-06): a Mini App form opened from a conversation shows the
    /// values the conversation already has. <see langword="null"/> when the chat has no draft.
    /// </summary>
    Task<DraftSnapshot?> FindAsync(string bot, long chatId, CancellationToken cancellationToken = default);
}

/// <summary>A conversation's state as something outside the engine may read it: which flow, which step, which values.</summary>
public sealed record DraftSnapshot(string ModuleCode, string FlowCode, string StepCode, FlowDraft Draft);

/// <summary>
/// What <c>/start inv_&lt;code&gt;</c> means (plan/08 §4). Part 18 issues invites; until then nothing resolves one,
/// and an unknown code simply leads to the ordinary onboarding rather than to an error.
/// </summary>
public interface IInviteResolver
{
    /// <summary>The phone an invite code was issued for, or <see langword="null"/> when it is unknown or spent.</summary>
    Task<string?> ResolveAsync(string code, CancellationToken cancellationToken = default);
}
