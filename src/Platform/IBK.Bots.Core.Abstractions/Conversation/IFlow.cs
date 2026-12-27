using IBK.Bots.Core.Abstractions.Telegram;

namespace IBK.Bots.Core.Abstractions.Conversation;

/// <summary>What a step is willing to be given (UI_KIT §5). Anything else the engine answers with a hint.</summary>
[Flags]
public enum StepInput
{
    /// <summary>Only the buttons of this step; everything typed or sent gets a hint.</summary>
    Buttons = 0,

    Text = 1,

    Photo = 2,

    /// <summary>A shared contact — onboarding, and nothing else so far.</summary>
    Contact = 4,

    /// <summary>A file that is not an image (the office resource sheet, part 17).</summary>
    Document = 8,

    /// <summary>A person chosen in Telegram's picker (the admin panel's person form).</summary>
    SharedUser = 16,

    /// <summary>What a Mini App form sent back into the chat (the admin panel's person and object forms).</summary>
    WebAppData = 32,
}

/// <summary>
/// What actually arrived at a step, after the engine has checked that the step accepts it and that it is within the
/// limits of SECURITY §4. A step reads the one field it asked for.
/// </summary>
/// <param name="Kind">Which of the four it is.</param>
/// <param name="Button">The action behind the caption the person tapped, when they tapped one.</param>
/// <param name="Text">Typed text or a photo caption, already trimmed and normalised.</param>
/// <param name="Photos">The photos of this update, largest size each.</param>
/// <param name="Contact">The shared contact.</param>
/// <param name="SharedUsers">The people chosen in Telegram's picker.</param>
/// <param name="WebAppData">What a Mini App form sent back.</param>
/// <param name="Document">The file.</param>
/// <param name="Callback">The parsed payload when the step was reached by an inline button.</param>
/// <param name="MessageId">
/// The Telegram message that carried the input (part 13): a step that turns a message into a business row keeps it
/// as the row's idempotency key. Zero when the input did not come from a message.
/// </param>
public sealed record Input(
    StepInput Kind,
    string? Button = null,
    string? Text = null,
    IReadOnlyList<IncomingPhoto>? Photos = null,
    IncomingContact? Contact = null,
    IReadOnlyList<IncomingSharedUser>? SharedUsers = null,
    IncomingDocument? Document = null,
    CallbackData? Callback = null,
    int MessageId = 0,
    IncomingWebAppData? WebAppData = null)
{
    public bool IsButton(string action) => Button is not null && string.Equals(Button, action, StringComparison.Ordinal);
}

/// <summary>What a step decided (UI_KIT §6).</summary>
public enum StepOutcome
{
    /// <summary>Stay here and show the screen again, with <see cref="StepResult.Hint"/> above it.</summary>
    Stay = 0,

    /// <summary>Go to <see cref="StepResult.Step"/> of this flow.</summary>
    Next = 1,

    /// <summary>Back one step, keeping what has been filled in.</summary>
    Back = 2,

    /// <summary>Drop the draft and show the main menu.</summary>
    Menu = 3,

    /// <summary>The flow is done; <see cref="StepResult.Result"/> says what to tell the person.</summary>
    Finish = 4,

    /// <summary>
    /// Leave this flow and open the one named in <see cref="StepResult.Step"/> — a flow code, not a step code.
    /// The one case that needs it is a screen that lists what another module offers to do (part 17): the office
    /// cannot route into materials' steps, because knowing them is exactly what it must not do.
    /// </summary>
    Start = 5,
}

/// <summary>The answer a step gives the engine.</summary>
/// <param name="Outcome">What to do next.</param>
/// <param name="Step">The step code, for <see cref="StepOutcome.Next"/>.</param>
/// <param name="Hint">
/// The one line above the re-rendered screen, for <see cref="StepOutcome.Stay"/>; with <see cref="StepOutcome.Next"/>,
/// the line above the next screen — what the step just did («✅ Збережено»).
/// </param>
/// <param name="Result">What the person is told, for <see cref="StepOutcome.Finish"/>.</param>
/// <param name="FromTheTop">
/// With <see cref="StepOutcome.Next"/>: forget the steps walked so far, so that ◀️ from the new step leaves the flow
/// rather than revisiting them (part 13) — the flow starts over after it has handed one thing in.
/// </param>
/// <param name="Changed">
/// With <see cref="StepOutcome.Stay"/>: the handler changed what this step shows, so it is drawn again rather than
/// repeated. Staying normally repeats the screen the person just answered, which is right for a refusal — nothing
/// happened — and wrong for a button that did something, like ↩️ on a list of what was submitted today (part 14).
/// </param>
/// <param name="Values">With <see cref="StepOutcome.Start"/>: what the new flow's draft already knows.</param>
/// <param name="ObjectId">With <see cref="StepOutcome.Start"/>: the object it is about, when there is one.</param>
/// <param name="From">
/// With <see cref="StepOutcome.Next"/>: the step ◀️ Назад leads to from the new one. The path walked so far is cut
/// back to it — or replaced by it, when it was never walked — so a card opened at the end of the wizard that made
/// what it shows goes back to the list, not to the wizard's last question with its answers still filled in.
/// </param>
public sealed record StepResult(
    StepOutcome Outcome,
    string? Step = null,
    string? Hint = null,
    FlowResult? Result = null,
    bool FromTheTop = false,
    bool Changed = false,
    IReadOnlyDictionary<string, string>? Values = null,
    long? ObjectId = null,
    string? From = null)
{
    /// <summary>
    /// Go to <paramref name="step"/>. A step the person has already been through on the way here is returned to
    /// rather than visited twice: the path is cut back to it, so ◀️ from there is where it was the first time. A
    /// card's rename screen goes to the card; ◀️ from the card is the list again, not the rename screen.
    /// </summary>
    public static StepResult Next(string step) => new(StepOutcome.Next, Step: step);

    /// <summary>Go to <paramref name="step"/> as if the flow had just been opened: the navigation stack is emptied.</summary>
    public static StepResult Restart(string step) => new(StepOutcome.Next, Step: step, FromTheTop: true);

    /// <summary>Go to <paramref name="step"/> as if the person had come to it from <paramref name="from"/>; see <see cref="From"/>.</summary>
    public static StepResult Open(string step, string from) => new(StepOutcome.Next, Step: step, From: from);

    /// <summary>Show this step again with a hint — the answer to anything unexpected (UI_KIT §1.4).</summary>
    public static StepResult Stay(string? hint = null) => new(StepOutcome.Stay, Hint: hint);

    /// <summary>
    /// Stay here, but draw the step again: the handler changed what it shows. A person who presses ↩️ on a list has
    /// to see the list without that line, not the list with it and a hint saying it is gone.
    /// </summary>
    public static StepResult Redraw(string? hint = null) => new(StepOutcome.Stay, Hint: hint, Changed: true);

    public static StepResult Back { get; } = new(StepOutcome.Back);

    public static StepResult Menu { get; } = new(StepOutcome.Menu);

    public static StepResult Finish(FlowResult result) => new(StepOutcome.Finish, Result: result);

    /// <summary>
    /// Hand the person to another flow — by its code, with what is already known about it. The engine authorises
    /// the person against the registry and the settings before opening it, exactly as the main menu does, so a
    /// screen offering an action is never itself the permission to take it (SECURITY §3).
    /// </summary>
    public static StepResult Start(string flowCode, long? objectId = null, IReadOnlyDictionary<string, string>? values = null) =>
        new(StepOutcome.Start, Step: flowCode, Values: values, ObjectId: objectId);
}

/// <summary>
/// How a finished flow reads (NOTIFICATIONS §2/§4): a state, one human line, and the actions the person still has.
/// The same record is what a background job reports through <see cref="IFlowResults"/> when the work took longer than
/// the conversation.
/// </summary>
/// <param name="State">One of <see cref="ProcessingStates"/>.</param>
/// <param name="Summary">What happened, in one line, in the person's language.</param>
/// <param name="Next">What happens next or what to do; <see langword="null"/> when nothing does.</param>
/// <param name="Details">Up to six lines of detail — items, totals, a reviewer's comment.</param>
/// <param name="Actions">Inline buttons, when an action exists.</param>
/// <param name="SubjectType">What it is about (<c>submission</c>, <c>report</c>); for the log and the outbox key.</param>
/// <param name="SubjectId">The id of that subject.</param>
public sealed record FlowResult(
    string State,
    string Summary,
    string? Next = null,
    IReadOnlyList<string>? Details = null,
    IReadOnlyList<ScreenButton>? Actions = null,
    string? SubjectType = null,
    long? SubjectId = null);

/// <summary>
/// One conversation a module offers (UI_KIT §6): a code, and the steps it is made of. The first step is the entry.
/// A flow holds no state of its own — the draft is the state, and it belongs to the chat, not to the flow.
/// </summary>
public interface IFlow
{
    /// <summary>Stable code, stored in the draft: <c>expense</c>, <c>staffing</c>.</summary>
    string Code { get; }

    /// <summary>The module this flow belongs to; decides the breadcrumb, the limits and the draft's module.</summary>
    string ModuleCode { get; }

    /// <summary>Resource key of the button that starts this flow from the main menu.</summary>
    string MenuKey { get; }

    IReadOnlyList<IStep> Steps { get; }

    /// <summary>
    /// Who may start this flow when it is not the module's menu entry and not an operation (2026-10-15): the office's
    /// decision on a request, the estimator's correction of a note — flows of the materials module that a foreman never
    /// starts. Empty means the module's own menu roles decide, as for the entry flow.
    /// </summary>
    IReadOnlyList<string> AllowedRoles => [];
}

/// <summary>
/// One screen of a flow and what it does with what arrives (UI_KIT §6). A step is written as if nothing could go
/// wrong: the engine has already resolved the person, checked the input against <see cref="Accepts"/> and the limits,
/// and will turn anything thrown from here into an incident with a code.
/// </summary>
public interface IStep
{
    /// <summary>Stable code, stored in the draft and in the navigation stack.</summary>
    string Code { get; }

    StepInput Accepts => StepInput.Buttons;

    /// <summary>
    /// The chance to decide, on arrival, that there is nothing to ask — a foreman with one object never sees the
    /// object picker, a date step with only one legal day fills itself in. Returning <see langword="null"/> means
    /// "show me"; anything else moves the flow on without the person seeing this screen at all.
    /// </summary>
    Task<StepResult?> EnterAsync(FlowContext context, CancellationToken cancellationToken) =>
        Task.FromResult<StepResult?>(null);

    Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken);

    Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken);
}
