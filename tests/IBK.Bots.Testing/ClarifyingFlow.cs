using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Ui;

namespace IBK.Bots.Testing;

/// <summary>
/// A flow whose one step asks something back (UI_KIT §4). A clarification is the only thing in the conversation that
/// takes priority over navigation and the only thing the sweeper reminds anybody about, and no ready step of the UI
/// kit produces one — a module does, when what a person wrote is not enough. So the platform's own tests need a module
/// that asks, and this is the smallest one that does.
/// </summary>
public sealed class ClarifyingFlow : IFlow
{
    public const string FlowCode = "clarify";

    /// <summary>Its button in the main menu; untranslated on purpose, like the demo flow's.</summary>
    public const string Menu = "clarify.menu";

    public const string StepCode = "ask";

    /// <summary>What the step asks when it cannot use the answer — already in the person's language, as UI_KIT §4 wants.</summary>
    public const string Question = "Скільки саме мішків?";

    public string Code => FlowCode;

    public string ModuleCode => ModuleCodes.Staffing;

    public string MenuKey => Menu;

    public IReadOnlyList<IStep> Steps { get; } = [new AskingStep()];

    /// <summary>Takes a number; anything else is asked about once and then waited for.</summary>
    private sealed record AskingStep() : UiStep(StepCode, "clarify.title", null)
    {
        public override StepInput Accepts => StepInput.Text;

        public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken) =>
            Task.FromResult(new Screen(string.Empty, "clarify.what") { Keyboard = new ScreenKeyboard([]) });

        public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
        {
            if (input.Text is not { Length: > 0 } text || !text.Any(char.IsDigit))
            {
                context.Ask(Question, StepCode);
                return Task.FromResult(StepResult.Stay(Question));
            }

            return Task.FromResult(StepResult.Finish(new FlowResult(ProcessingStates.Done, DemoFlow.Written, Details: [text])));
        }
    }
}
