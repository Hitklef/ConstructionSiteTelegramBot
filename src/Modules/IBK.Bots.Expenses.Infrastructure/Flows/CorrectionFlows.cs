using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Reminders;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Ui;
using IBK.Bots.Expenses.Application.Abstractions;
using IBK.Bots.Expenses.Infrastructure.Submissions;

namespace IBK.Bots.Expenses.Infrastructure.Flows;

/// <summary>
/// The one-step conversations a card opens (plan/13 §4): a name to retype, a date to pick, another photo, an answer
/// to the model's question. Each is started over whatever the person was doing and returns them there when it is
/// done (<c>StartFlowAsync(..., suspendOpenDraft: true)</c>); the card itself is redrawn by the service, so the flow
/// finishes without a message of its own.
/// </summary>
public static class CorrectionFlows
{
    /// <summary>Draft keys every correction flow is started with.</summary>
    public const string SubmissionKey = "submission";

    public const string ItemKey = "item";

    public const string CardKey = "card";

    /// <summary>What a card's button hands the engine to open one of these flows.</summary>
    public static FlowStart Start(string flowCode, Submission submission, int? cardMessageId, int? item = null)
    {
        ArgumentNullException.ThrowIfNull(submission);

        Dictionary<string, string> values = new(StringComparer.Ordinal)
        {
            [SubmissionKey] = submission.Id.ToString(CultureInfo.InvariantCulture),
        };
        if (cardMessageId is { } card)
        {
            values[CardKey] = card.ToString(CultureInfo.InvariantCulture);
        }

        if (item is { } index)
        {
            values[ItemKey] = index.ToString(CultureInfo.InvariantCulture);
        }

        return new FlowStart(flowCode, submission.ObjectId, values);
    }

    internal static long Submission(FlowContext context) =>
        long.TryParse(context.Draft.Get<string>(SubmissionKey), NumberStyles.None, CultureInfo.InvariantCulture, out long id) ? id : 0;

    internal static int Item(FlowContext context) =>
        int.TryParse(context.Draft.Get<string>(ItemKey), NumberStyles.None, CultureInfo.InvariantCulture, out int item) ? item : 0;

    internal static int? Card(FlowContext context) =>
        int.TryParse(context.Draft.Get<string>(CardKey), NumberStyles.None, CultureInfo.InvariantCulture, out int card) ? card : null;

    /// <summary>A silent finish: the card was redrawn, the person goes back to where they were.</summary>
    internal static StepResult Done { get; } = new(StepOutcome.Finish);
}

/// <summary>✏️ Назва: the current name in a copy block, the new one typed (UI_KIT §4 <c>CopyBlock</c>).</summary>
public sealed class FixNameFlow(SubmissionService submissions, ISubmissionStore store) : IFlow
{
    public const string FlowCode = "expenses.fix_name";

    public string Code => FlowCode;

    public string ModuleCode => ModuleCodes.Expenses;

    public string MenuKey => "expenses.fix_name.title";

    public IReadOnlyList<IStep> Steps { get; } = [new NameStep(submissions, store)];

    private sealed record NameStep(SubmissionService Submissions, ISubmissionStore Store) : UiStep("name", "expenses.fix_name.title", null)
    {
        public override StepInput Accepts => StepInput.Text;

        public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            Submission? submission = await Store.FindAsync(CorrectionFlows.Submission(context), cancellationToken);
            int item = CorrectionFlows.Item(context);
            string original = submission?.Prepared is { } prepared && item < prepared.Items.Count ? prepared.Items[item].Name : string.Empty;

            return new Screen(
                Where(context, ModuleCodes.Expenses, TitleKey),
                context.Text("expenses.fix_name.what"),
                context.Text("expenses.fix_name.next"))
            {
                Details = original.Length > 0 ? [original] : [],
                Monospace = true,
                Keyboard = new ScreenKeyboard([]),
            };
        }

        public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(input);

            if (input.Text is not { Length: >= 2 } name)
            {
                return StepResult.Stay(context.Text("expenses.fix_name.hint"));
            }

            string? refused = await Submissions.SetNameAsync(CorrectionFlows.Submission(context), CorrectionFlows.Item(context), name, context.User, CorrectionFlows.Card(context), cancellationToken);
            return refused is null ? CorrectionFlows.Done : StepResult.Finish(new FlowResult(ProcessingStates.Cancelled, refused));
        }
    }
}

/// <summary>📅 Дата: the platform's date step, then the card redrawn with the new day.</summary>
public sealed class FixDateFlow(SubmissionService submissions) : IFlow
{
    public const string FlowCode = "expenses.fix_date";

    public const string DateKey = "day";

    public string Code => FlowCode;

    public string ModuleCode => ModuleCodes.Expenses;

    public string MenuKey => "expenses.fix_date.title";

    public IReadOnlyList<IStep> Steps { get; } =
    [
        new DateStep("date", ModuleCodes.Expenses, "apply", DateKey),
        new ApplyDateStep(submissions),
    ];

    /// <summary>Entered right after the date step: applies the day and finishes without a screen of its own.</summary>
    private sealed record ApplyDateStep(SubmissionService Submissions) : UiStep("apply", "expenses.fix_date.title", null)
    {
        public override async Task<StepResult?> EnterAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            if (!DateOnly.TryParseExact(context.Draft.Get<string>(DateKey), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day))
            {
                return StepResult.Back;
            }

            string? refused = await Submissions.SetDateAsync(CorrectionFlows.Submission(context), day, context.User, CorrectionFlows.Card(context), cancellationToken);
            return refused is null ? CorrectionFlows.Done : StepResult.Finish(new FlowResult(ProcessingStates.Cancelled, refused));
        }

        public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken) =>
            Task.FromResult(new Screen(string.Empty, string.Empty));

        public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken) =>
            Task.FromResult(StepResult.Back);
    }
}

/// <summary>📷 Інше фото: the submission is read again from a new photo, with the previous result as context.</summary>
public sealed class FixPhotoFlow(SubmissionService submissions) : IFlow
{
    public const string FlowCode = "expenses.fix_photo";

    public string Code => FlowCode;

    public string ModuleCode => ModuleCodes.Expenses;

    public string MenuKey => "expenses.fix_photo.title";

    public IReadOnlyList<IStep> Steps { get; } = [new PhotoStep(submissions)];

    private sealed record PhotoStep(SubmissionService Submissions) : UiStep("photo", "expenses.fix_photo.title", null)
    {
        public override StepInput Accepts => StepInput.Photo;

        public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            return Task.FromResult(new Screen(
                Where(context, ModuleCodes.Expenses, TitleKey),
                context.Text("expenses.fix_photo.what"),
                context.Text("expenses.fix_photo.next"))
            {
                Keyboard = new ScreenKeyboard([]),
            });
        }

        public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(input);

            if (input.Photos is not { Count: 1 } photos)
            {
                return StepResult.Stay(context.Text("expenses.photo.hint"));
            }

            IncomingPhoto photo = photos[0];
            if (await Submissions.SeenBeforeAsync(photo.FileUniqueId, cancellationToken))
            {
                return StepResult.Stay(context.Text("expenses.photo.duplicate"));
            }

            string? refused = await Submissions.ReplacePhotoAsync(CorrectionFlows.Submission(context), photo, input.Text, context.User, cancellationToken);
            return refused is null
                ? StepResult.Finish(new FlowResult(ProcessingStates.Received, context.Text("expenses.fix_photo.accepted")))
                : StepResult.Finish(new FlowResult(ProcessingStates.Cancelled, refused));
        }
    }
}

/// <summary>✍️ Відповісти: the answer to the model's question, which then reads the submission again (UI_KIT §4 <c>ClarificationPrompt</c>).</summary>
public sealed class AnswerFlow(SubmissionService submissions, ISubmissionStore store) : IFlow
{
    public const string FlowCode = "expenses.answer";

    public string Code => FlowCode;

    public string ModuleCode => ModuleCodes.Expenses;

    public string MenuKey => "expenses.answer.title";

    public IReadOnlyList<IStep> Steps { get; } = [new AnswerStep(submissions, store)];

    private sealed record AnswerStep(SubmissionService Submissions, ISubmissionStore Store) : UiStep("answer", "expenses.answer.title", null)
    {
        public override StepInput Accepts => StepInput.Text;

        public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            Submission? submission = await Store.FindAsync(CorrectionFlows.Submission(context), cancellationToken);
            List<string> lines = [];
            if (submission?.Prepared is { Question: { Length: > 0 } question })
            {
                lines.Add(question);
            }

            if (submission?.Prepared is { Example: { Length: > 0 } example })
            {
                lines.Add(context.Text("expenses.card.question.example", example));
            }

            // The question has priority over navigation until it is answered (UI_KIT §4): the engine reminds after a while.
            context.Ask(lines.Count > 0 ? lines[0] : context.Text("expenses.answer.what"), Code);

            return new Screen(
                Where(context, ModuleCodes.Expenses, TitleKey),
                context.Text("expenses.answer.what"),
                context.Text("expenses.answer.next"))
            {
                Details = lines,
                Keyboard = new ScreenKeyboard([]),
            };
        }

        public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(input);

            if (input.Text is not { Length: >= 1 } answer)
            {
                return StepResult.Stay(context.Text("expenses.answer.hint"));
            }

            string? refused = await Submissions.AnswerAsync(CorrectionFlows.Submission(context), answer, context.User, cancellationToken);
            return refused is null
                ? StepResult.Finish(new FlowResult(ProcessingStates.Received, context.Text("expenses.answer.accepted")))
                : StepResult.Finish(new FlowResult(ProcessingStates.Cancelled, refused));
        }
    }
}
