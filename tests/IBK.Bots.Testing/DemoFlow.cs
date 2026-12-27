using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Ui;

namespace IBK.Bots.Testing;

/// <summary>
/// A flow made of nothing but the platform's own steps (plan/08 §5): object → date → text → confirmation. It is what
/// a module will look like in part 13, minus the domain, so it exercises every seam a module author touches — the
/// picker's skip, the date parser, the text prompt, the policy gate, the navigation and the result — without waiting
/// for a module to exist.
/// Its code is <c>expense_text</c>, the flow part 14 will really build, so the confirmation policy it is gated by is a
/// key the catalogue already declares rather than one invented for a test. Its prompts, on the other hand, are keys
/// with no translation anywhere (<c>demo.*</c>), which is deliberate: an untranslated key renders as itself, so a test
/// can see which screen it is on without depending on a sentence somebody may reword.
/// </summary>
public sealed class DemoFlow : IFlow
{
    /// <summary>Where the typed text lands in the draft; a test reads it back from there.</summary>
    public const string TextKey = "what";

    /// <summary>Where the chosen day lands.</summary>
    public const string DayKey = "day";

    public const string ObjectStepCode = "object";

    public const string DateStepCode = "date";

    public const string TextStepCode = "text";

    public const string ConfirmStepCode = "confirm";

    /// <summary>What the flow writes on ✅, in the one line a person reads.</summary>
    public const string Written = "Записано";

    /// <summary>The flow's code, and with it the <c>confirm.expense_text</c> policy that gates its card.</summary>
    public const string FlowCode = "expense_text";

    /// <summary>
    /// The caption of its button in the main menu. Its translation in <c>DemoTexts.resx</c> is the key itself in all
    /// three languages, so it renders as itself in a chat and still exists for the catalogue contract (part 24).
    /// </summary>
    public const string Menu = "expenses.demo.menu";

    /// <summary>The prompt of its one typed step, translated the same way.</summary>
    public const string TextPrompt = "expenses.demo.text";

    public DemoFlow(IUserModuleState state, PolicyGate policy, Func<FlowContext, CancellationToken, Task<FlowResult>>? complete = null)
    {
        Completed = complete ?? ((context, _) => Task.FromResult(new FlowResult(
            ProcessingStates.Done,
            Written,
            Details: [context.Draft.Get<string>(TextKey) ?? string.Empty],
            SubjectType: "demo",
            SubjectId: 1)));

        Steps =
        [
            new ObjectStep(ObjectStepCode, ModuleCodes.Expenses, DateStepCode, state),
            new DateStep(DateStepCode, ModuleCodes.Expenses, TextStepCode, DayKey),
            new TextStep(TextStepCode, ModuleCodes.Expenses, TextPrompt, TextKey, ConfirmStepCode),
            new ConfirmStep(
                ConfirmStepCode,
                ModuleCodes.Expenses,
                context => [context.Draft.Get<string>(TextKey) ?? string.Empty],
                (context, token) => Completed(context, token),
                EditStep: TextStepCode,
                Policy: policy,
                FlowCode: Code),
        ];
    }

    /// <summary>What ✅ does; a test replaces it to see that the policy gate reached it.</summary>
    public Func<FlowContext, CancellationToken, Task<FlowResult>> Completed { get; }

    public string Code => FlowCode;

    public string ModuleCode => ModuleCodes.Expenses;

    public string MenuKey => Menu;

    public IReadOnlyList<IStep> Steps { get; }
}
