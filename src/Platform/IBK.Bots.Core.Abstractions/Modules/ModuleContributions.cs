using IBK.Bots.Core.Abstractions.Conversation;

namespace IBK.Bots.Core.Abstractions.Modules;

/// <summary>
/// What a module contributes to parts of the platform that do not exist yet (plan/09 §4). They are declared here, in
/// the one project every module already references, so that <c>IBotModule</c> is complete from part 09 and the part
/// that owns each of them adds its implementation without reopening the contract.
/// <para>
/// Every one of them is an interface with properties, or a class with init-only properties, and never a positional
/// record: the owning part will add members, and a module written today must still compile then. That is the answer
/// to the growth risk plan/09 §8 names.
/// </para>
/// </summary>
public static class ModuleContributions
{
    /// <summary>The largest number of anything a module may contribute; a list longer than this is a bug, not a menu.</summary>
    public const int Limit = 64;
}

/// <summary>
/// An action a module exposes for somebody else's screen to start (plan/09 §4, plan/17 §4): the office module renders
/// "позначити замовленим" and "ручна поставка" without ever referencing the materials module, and the admin module
/// does the same. It is a role-gated flow with a code — nothing more, because a module operation that needed more
/// would be a flow of the caller's own.
/// </summary>
public interface IModuleOperation
{
    /// <summary>Stable code, namespaced by module: <c>materials.mark_ordered</c>.</summary>
    string Code { get; }

    string ModuleCode { get; }

    /// <summary>Who may start it; empty means everybody the module is available to.</summary>
    IReadOnlyList<string> AllowedRoles { get; }

    /// <summary>Resource key of the caption the calling module renders.</summary>
    string CaptionKey { get; }

    /// <summary>The flow that carries it out.</summary>
    IFlow Flow { get; }

    /// <summary>
    /// The Mini App page this operation is, when it is one (2026-10-15: «📊 Звіти»). A menu that offers the operation
    /// draws a button opening the page whenever the app is published, and starts <see cref="Flow"/> in the chat when it
    /// is not — the chat flow is the fallback, not a second way in. Null for an operation that is a conversation.
    /// </summary>
    string? PageRoute => null;
}

/// <summary>
/// A decision somebody has to take on a module's record (plan/25 §4). Part 25 adds the members that need its own
/// vocabulary — rendering the card, applying a verdict, offering a correction flow; what is fixed now is the identity,
/// because the registry has to be able to refuse two handlers of one kind before part 25 exists.
/// </summary>
public interface IApprovalHandler
{
    /// <summary>What is being approved: <c>materials.request</c>, <c>materials.invoice</c>.</summary>
    string Kind { get; }

    string ModuleCode { get; }

    /// <summary>
    /// The card the decider sees: what was submitted, by whom, for which object, and the buttons Core draws under it.
    /// Rendered per viewer because two people may read it in two languages, and re-rendered after the decision so the
    /// card on every phone becomes the record of what was decided rather than an offer that no longer stands.
    /// </summary>
    Task<Screen> RenderCardAsync(Approvals.Approval approval, MasterData.UserInfo viewer, string language, CancellationToken cancellationToken);

    /// <summary>
    /// Makes the decision true in the module's own data, on the connection and inside the transaction Core opened
    /// (<see cref="Approvals.ApprovalContext"/>). It either completes with Core's own write or is rolled back with
    /// it: a decision that was announced and not applied is the one outcome this mechanism may never produce, and
    /// that guarantee is only real if both halves are one transaction.
    /// </summary>
    Task ApplyAsync(Approvals.ApprovalContext context, CancellationToken cancellationToken);

    /// <summary>
    /// The flow that ✏️ opens, when this kind can be corrected in a conversation rather than only accepted or
    /// refused; <see langword="null"/> when it cannot, and then Core does not draw the button.
    /// </summary>
    IFlow? CorrectionFlow(Approvals.Approval approval) => null;

    /// <summary>
    /// The flow that ✅ opens, when approving this kind takes more than one tap — the estimator approves a request by
    /// giving it a date, for the whole request or line by line (plan/25 §10, 2026-10-07). The flow is started with
    /// the approval's id under <see cref="Approvals.ApprovalFlowValues.ApprovalId"/> and decides through
    /// <see cref="Approvals.IApprovals.DecideAsync"/> itself. <see langword="null"/>, the default, keeps ✅ the
    /// decision.
    /// </summary>
    IFlow? ApproveFlow(Approvals.Approval approval) => null;

    /// <summary>The caption of ✅ on this kind's card; Core's «✅ Провести» unless the kind says otherwise.</summary>
    string ApproveCaptionKey => "approval.approve";

    /// <summary>
    /// The line a settled card of this kind ends on for <paramref name="status"/> — «📅 Погодив {0}, {1}» rather than
    /// «✅ Провів {0}, {1}» for a request — or <see langword="null"/> for Core's own <c>approval.settled.&lt;status&gt;</c>.
    /// The text takes the decider's name and the time.
    /// </summary>
    string? SettledKey(string status) => null;

    /// <summary>
    /// What the person who submitted the thing reads once it is decided, in their language; <see langword="null"/>
    /// for Core's own message (the card's first line, who decided and when, the reason). A request approved with
    /// dates is told the dates, which is the whole of what the foreman waited for. <see cref="string.Empty"/> when the
    /// module tells the requester itself — a posted delivery is announced by the posting, with the estimator's comment
    /// (2026-10-07: until then the foreman got «✅ Провів …» and «✔️ Накладну … проведено» for one decision).
    /// </summary>
    Task<string?> RequesterMessageAsync(Approvals.Approval approval, MasterData.UserInfo requester, string language, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(null);

    /// <summary>
    /// The module's own reason why this decision cannot be taken right now — a document with lines nobody has
    /// bound yet cannot be posted whole — as the sentence the decider reads, in their language;
    /// <see langword="null"/> when the decision may go ahead. Asked before Core's own write, so a refusal costs
    /// nothing and changes nothing (2026-10-02).
    /// </summary>
    Task<string?> RefuseAsync(Approvals.Approval approval, Approvals.ApprovalDecision decision, MasterData.UserInfo actor, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(null);
}

/// <summary>
/// A thing a module can notice is missing and remind somebody about (plan/10 §4). Release 1 has one:
/// <c>staffing_missing</c>, from the staffing module of part 14.
/// </summary>
public interface IReminderKind
{
    /// <summary>Stable code stored in <c>reminder_rules.kind</c>.</summary>
    string Code { get; }

    string ModuleCode { get; }

    /// <summary>Resource key of the line the person reads in the reminder.</summary>
    string TextKey { get; }

    /// <summary>
    /// Whether this person still owes this thing for this day — the whole point of <c>only_if_missing</c>: a foreman
    /// who already sent his report is not reminded about it.
    /// </summary>
    Task<bool> IsMissingAsync(long userId, long? objectId, DateOnly day, CancellationToken cancellationToken);

    /// <summary>What "👷 Подати зараз" opens: the module's flow, with the object already chosen.</summary>
    Reminders.FlowStart StartAction(long? objectId);
}

/// <summary>
/// A page a module contributes to the Mini App (plan/20 §4) without referencing the Mini App project. Part 20 added
/// the rendering member, and made it return a <see cref="MiniApp.MiniAppPage"/> rather than markup: a module says
/// what the page contains, the shell decides how it looks, and nothing here knows that the Mini App is HTTP.
/// </summary>
public interface IMiniAppPageProvider
{
    /// <summary>Route under <c>/app/</c>, without a leading slash: <c>office/review</c>.</summary>
    string Route { get; }

    string ModuleCode { get; }

    /// <summary>
    /// Resource key of the page's name on the home screen, in the module's own <c>.resx</c> in all three languages —
    /// the same bargain as a module's menu caption, and for the same reason: the platform lists the page without
    /// knowing what it is called.
    /// </summary>
    string TitleKey { get; }

    /// <summary>Who may open it; empty means everybody the module is available to.</summary>
    IReadOnlyList<string> AllowedRoles { get; }

    /// <summary>
    /// Whether the home screen lists it. A page reached only from a chat button — a report run, one record — has
    /// nothing to offer somebody who arrived without an id, and a link to it would be a link to an error.
    /// </summary>
    bool OnHome => true;

    /// <summary>
    /// Whether the «📊 Звіти» page lists it (2026-10-15): a report of a module, opened by name and then narrowed by
    /// the page's own questions — an object, a period. The platform draws the list; the module draws the report.
    /// </summary>
    bool OnReports => false;

    /// <summary>
    /// The page for this person and this address. Authorisation has already been checked against
    /// <see cref="AllowedRoles"/>, but an id in the query is the page's own to verify — SECURITY §5 wants ownership
    /// checked on every request, and only the page knows what owning its subject means.
    /// </summary>
    Task<MiniApp.MiniAppPage> RenderAsync(
        MiniApp.MiniAppContext context,
        CancellationToken cancellationToken);
}

/// <summary>
/// A report a module declares (plan/19 §4); the definitions are seeded into <c>core.reports</c> on start, and the
/// engine of part 19 builds everything a person sees — the questions, the run, the file — out of this and the SQL
/// function it names. Nothing about a report is code.
/// </summary>
public sealed class ReportDefinition
{
    public required string Code { get; init; }

    public required string ModuleCode { get; init; }

    public required string NameKey { get; init; }

    public string? DescriptionKey { get; init; }

    /// <summary>The <c>reports.*</c> SQL function behind it; the engine of part 19 calls it.</summary>
    public required string FunctionName { get; init; }

    /// <summary>
    /// The questions asked before it runs, in the order they are asked — which is also the order the function's
    /// arguments are in (plan/19 §4). An empty list is a report that runs the moment it is chosen.
    /// </summary>
    public IReadOnlyList<Reports.ReportParameter> Parameters { get; init; } = [];

    /// <summary>Who may run it; empty means everybody the module is available to.</summary>
    public IReadOnlyList<string> AllowedRoles { get; init; } = [];

    /// <summary>How many rows a run may return before it becomes a file instead of a message.</summary>
    public int RowLimit { get; init; } = 1000;

    public int SortOrder { get; init; }
}

/// <summary>
/// A recurring job a module wants on the scheduler (plan/10 §4). The <see cref="Kind"/> is what
/// <c>IJobHandler.Kind</c> answers to; a definition whose kind no handler serves stops the process at startup, which
/// is the check plan/10 §4 asks for one part early and for nothing.
/// </summary>
public sealed class JobDefinition
{
    public required string Kind { get; init; }

    public required string ModuleCode { get; init; }

    /// <summary>Five-field cron in Kyiv time; the scheduler of part 10 re-schedules the job from it after each run.</summary>
    public required string Cron { get; init; }

    /// <summary>What the job is given, as JSON; most need nothing.</summary>
    public string? Payload { get; init; }

    /// <summary>
    /// Whether the very first registration of this kind is due immediately rather than at the next cron. Almost
    /// nothing needs it: a nightly purge that waits until tonight has lost nothing. It exists for the jobs whose
    /// absence <i>breaks</i> something — the log partitions, without which a write has nowhere to go — where a
    /// deployment on a day the partitions ran out would otherwise be broken until the small hours.
    /// <para>
    /// Only the first registration: an existing row keeps its own due time, so a restart never drags a schedule
    /// forward and a job does not run on every deployment.
    /// </para>
    /// </summary>
    public bool RunAtStart { get; init; }
}
