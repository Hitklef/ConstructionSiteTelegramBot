using IBK.Bots.Core.Abstractions.Conversation;

namespace IBK.Bots.Core.Abstractions.Notifications;

/// <summary>
/// What a message is about: the module's own record, named the way the person would recognise it (NOTIFICATIONS §4).
/// Core never looks inside the subject — it only needs enough to name it, to find the right person, and to know that
/// two messages are about the same thing.
/// </summary>
/// <param name="ModuleCode">Whose record it is; decides the emoji and the limits.</param>
/// <param name="SubjectType">The module's word for the thing (<c>submission</c>, <c>request</c>).</param>
/// <param name="SubjectId">Its id inside the module.</param>
/// <param name="UserId">The person this concerns.</param>
/// <param name="ObjectId">The construction object, when it has one; a message names it so it is recognisable.</param>
/// <param name="Reference">What a person calls it out loud: <c>SON-00045</c>, <c>чек 14:32</c>.</param>
public sealed record NotifySubject(
    string ModuleCode,
    string SubjectType,
    long SubjectId,
    long UserId,
    long? ObjectId = null,
    string? Reference = null)
{
    /// <summary>
    /// <c>&lt;module&gt;:&lt;subject_type&gt;:&lt;subject_id&gt;:&lt;event&gt;[:&lt;date&gt;]</c> (DB_SCHEMA §1.4).
    /// Modules never build this themselves — that is the point of them not being allowed to enqueue directly.
    /// </summary>
    public string Key(string what, DateOnly? day = null) =>
        day is { } date
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{ModuleCode}:{SubjectType}:{SubjectId}:{what}:{date:yyyy-MM-dd}")
            : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{ModuleCode}:{SubjectType}:{SubjectId}:{what}");
}

/// <summary>
/// One thing that happened to a long-running subject (NOTIFICATIONS §3.5): approved, ordered, delivered, cancelled.
/// Several of them inside <c>notify.coalesce_seconds</c> become one message, which is why a comment travels with its
/// event rather than in a message of its own — a rejection and its reason must never arrive separately.
/// </summary>
/// <param name="Code">The module's own event name, used in the dedup key and as the text key's suffix.</param>
/// <param name="State">The unified state this leaves the subject in (<see cref="ProcessingStates"/>).</param>
/// <param name="TextKey">Resource key of the line the person reads.</param>
/// <param name="Arguments">What that line is formatted with.</param>
/// <param name="Comment">A human's own words, quoted verbatim — a reviewer's reason, most often.</param>
public sealed record StatusEvent(
    string Code,
    string State,
    string TextKey,
    IReadOnlyList<string>? Arguments = null,
    string? Comment = null);

/// <summary>
/// What a module tells Core when something happens to somebody's submission (plan/23 §4). A module never decides
/// whether to send directly or to queue, whether to edit a card or write a new message, whether two things are one
/// message, or what a dedup key looks like. It raises the event; Core applies the eight rules of NOTIFICATIONS §3
/// once, for everybody.
/// </summary>
public interface INotifyUser
{
    /// <summary>
    /// "Прийняв, обробляю" — sent directly, within a second, always (NOTIFICATIONS §3.1). It also starts the clock
    /// for the progress notice, and says honestly when a dependency this work needs is degraded (§3.7).
    /// </summary>
    /// <returns>The message id of the acknowledgement, so a later result can edit it instead of piling up.</returns>
    Task<int?> AcknowledgeAsync(
        NotifySubject subject,
        string bot,
        long chatId,
        string textKey,
        IReadOnlyList<string>? arguments = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// What became of it (NOTIFICATIONS §3.3): one message, with the state's icon, what happened, what happens next
    /// and any actions. It edits the acknowledgement when that is still the last thing on screen.
    /// </summary>
    Task ResultAsync(NotifySubject subject, FlowResult result, int? editMessageId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// One meaningful event of a long process (NOTIFICATIONS §3.5). Events for one subject inside the coalescing
    /// window arrive as a single message listing them, in the order they happened.
    /// </summary>
    Task StatusAsync(NotifySubject subject, StatusEvent status, CancellationToken cancellationToken = default);

    /// <summary>
    /// The platform telling somebody about itself — maintenance, a dependency that came back. Rare by design: the
    /// rule that there is nothing else (§3.8) is what keeps the other messages worth reading.
    /// </summary>
    Task ServiceNoticeAsync(long userId, string bot, string textKey, IReadOnlyList<string>? arguments = null, CancellationToken cancellationToken = default);
}

/// <summary>What is degraded right now, in the words a person needs rather than the ones an engineer would use.</summary>
/// <param name="Code">The dependency: <c>ai</c>, <c>drive</c>, <c>database</c>.</param>
/// <param name="TextKey">The sentence the acknowledgement appends, naming the fallback (NOTIFICATIONS §3.7).</param>
/// <param name="Since">When it started; an operator's question, not the person's.</param>
public sealed record DegradedDependency(string Code, string TextKey, DateTimeOffset Since);

/// <summary>
/// Which dependencies are unwell at this moment (plan/23 §4). It exists so that an acknowledgement can be honest at
/// the moment of submission — "фото збережено, розпізнавання зараз недоступне, офіс внесе вручну" — instead of
/// promising something the platform already knows it cannot do. Part 11 reports the AI, part 12 the Drive, part 24's
/// breakers the rest.
/// </summary>
public interface IServiceState
{
    /// <summary>Everything degraded now; empty when all is well, which is the normal case.</summary>
    IReadOnlyList<DegradedDependency> Degraded { get; }

    /// <summary>Marks a dependency degraded, with the sentence a person should read about it.</summary>
    void Degrade(string code, string textKey);

    /// <summary>
    /// The same for a dependency that is absent by configuration — AI switched off on purpose: acknowledgements say
    /// so just the same, but the start is not a warning (a clean start logs no yellow line, 2026-09-27).
    /// </summary>
    void DegradeByConfiguration(string code, string textKey) => Degrade(code, textKey);

    /// <summary>It works again.</summary>
    void Restore(string code);

    /// <summary>Whether this particular dependency is usable right now.</summary>
    bool IsHealthy(string code);
}

/// <summary>The dependencies the platform reports on; each has a text key beside it in the catalogue.</summary>
public static class Dependencies
{
    /// <summary>Recognition — the AI runtime of part 11.</summary>
    public const string Ai = "ai";

    /// <summary>File storage — the Drive of part 12.</summary>
    public const string Drive = "drive";

    public const string Database = "database";

    /// <summary>Telegram itself, as seen from the outbox (part 24): messages go out late while it is degraded.</summary>
    public const string Telegram = "telegram";

    /// <summary>The disk the photo buffer lives on (part 24): photos are refused while it is nearly full.</summary>
    public const string Storage = "storage";

    /// <summary>Every dependency the platform reports on.</summary>
    public static IReadOnlyList<string> All { get; } = [Ai, Drive, Database, Telegram, Storage];

    /// <summary>The sentence an acknowledgement appends while this dependency is down.</summary>
    public static string TextKey(string code) => "service." + code + ".degraded";
}
