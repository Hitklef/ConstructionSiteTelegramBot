using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Ui;

namespace IBK.Bots.Admin.Infrastructure.Flows;

/// <summary>
/// 📡 Стан (plan/18 §4): one screen that answers "is it working". Every number on it is read from the thing that
/// owns it, and the one conversation-shaped thing it offers is 🧹 — letting go of somebody who is stuck halfway
/// through a sentence, which is the support request an administrator of this system actually gets.
/// </summary>
internal static class StatusSteps
{
    public static IEnumerable<IStep> All(AdminCards cards, PlatformStatus status) => [new Step(cards, status)];

    private sealed record Step(AdminCards Cards, PlatformStatus Status)
        : UiStep(AdminSteps.Status, "admin.status.title", AdminSteps.Back)
    {
        public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            StatusSnapshot snapshot = await Status.ReadAsync(cancellationToken);
            List<string> details = [.. AdminCards.Status(context, snapshot)];

            if (snapshot.Drafts.Count > 0)
            {
                details.Add(string.Empty);
                details.Add(context.Text("admin.status.drafts.title"));
                details.AddRange(snapshot.Drafts.Select(draft => context.Text(
                    "admin.status.draft",
                    draft.FullName.Length == 0 ? context.Text("admin.status.draft.stranger") : draft.FullName,
                    draft.FlowCode,
                    AdminCards.Moment(draft.StartedAt))));
            }

            return new Screen(
                Where(context, ModuleCodes.Admin, "admin.status.title"),
                context.Text("admin.status.what"),
                context.Text("admin.status.next"))
            {
                Details = details,
                Monospace = true,
                Inline =
                [
                    .. snapshot.Drafts
                        .Where(static draft => draft.UserId is not null)
                        .Select(draft => (IReadOnlyList<ScreenButton>)
                        [
                            new ScreenButton(
                                context.Text("admin.status.reset", draft.FullName.Length == 0
                                    ? draft.UserId!.Value.ToString(CultureInfo.InvariantCulture)
                                    : draft.FullName),
                                Callbacks.AdminCallbacks.Reset(draft.UserId!.Value)),
                        ]),
                ],
                Keyboard = ScreenKeyboard.Pairs([]),
            };
        }

        public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            // The screen is a reading; the only thing to press is an inline button, and those are the handler's.
            return Task.FromResult(StepResult.Redraw());
        }
    }
}
