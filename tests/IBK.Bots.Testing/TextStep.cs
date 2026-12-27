using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Ui;

namespace IBK.Bots.Testing;

/// <summary>
/// Free text as a step of the UI kit's shape — the test doubles' one typed step (the demo flow, the probe module,
/// the test jobs). No module of the bot asks for free text this way, so the kit itself no longer carries it
/// (2026-10-15); it lives with the doubles that need a step a person types into.
/// </summary>
/// <param name="Code">Step code.</param>
/// <param name="ModuleCode">The module, for the breadcrumb.</param>
/// <param name="WhatKey">Resource key of the prompt; <c>&lt;key&gt;.next</c> and <c>&lt;key&gt;.hint</c> beside it.</param>
/// <param name="DraftKey">Where the text is stored.</param>
/// <param name="Next">Where to go once something was typed.</param>
/// <param name="MinimumLength">Below this the step asks again rather than storing an accidental tap.</param>
public sealed record TextStep(string Code, string ModuleCode, string WhatKey, string DraftKey, string? Next, int MinimumLength = 2)
    : UiStep(Code, WhatKey + ".title", Next)
{
    public override StepInput Accepts => StepInput.Text;

    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Task.FromResult(new Screen(
            Where(context, ModuleCode, TitleKey),
            context.Text(WhatKey),
            context.Text(WhatKey + ".next"))
        {
            Keyboard = new ScreenKeyboard([]),
        });
    }

    public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (input.Text is not { } text || text.Length < MinimumLength)
        {
            return Task.FromResult(StepResult.Stay(context.Text(WhatKey + ".hint")));
        }

        context.Draft.Set(DraftKey, text);
        return Task.FromResult(Advance());
    }
}
