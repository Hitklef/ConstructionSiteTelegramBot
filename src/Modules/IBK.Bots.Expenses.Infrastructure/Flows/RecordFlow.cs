using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Ui;
using IBK.Bots.Expenses.Application.Abstractions;
using IBK.Bots.Expenses.Infrastructure.Persistence.Entities;
using IBK.Bots.Expenses.Infrastructure.Submissions;

namespace IBK.Bots.Expenses.Infrastructure.Flows;

/// <summary>
/// The one conversation of this module (plan/13 §4, plan/00 §5.2): object → ✍️ Текст / 📷 Фото / 📋 Мої записи →
/// the content → an acknowledgement, and back to the object step (which a foreman with one object never sees, so
/// they land on the format again). Handing something in never finishes the flow: the next receipt is one tap away.
/// </summary>
public sealed class RecordFlow(IUserModuleState state, SubmissionService submissions) : IFlow
{
    public const string FlowCode = "expenses.record";

    public const string ObjectStepCode = "object";

    public const string KindStepCode = "kind";

    public const string TextStepCode = "text";

    public const string PhotoStepCode = "photo";

    public const string RecordsStepCode = "records";

    /// <summary>The draft key of the chosen format.</summary>
    public const string KindKey = "kind";

    public string Code => FlowCode;

    public string ModuleCode => ModuleCodes.Expenses;

    public string MenuKey => ExpensesTexts.Menu;

    public IReadOnlyList<IStep> Steps { get; } =
    [
        new ObjectStep(ObjectStepCode, ModuleCodes.Expenses, KindStepCode, state),
        new ChoiceStep(
            KindStepCode,
            ModuleCodes.Expenses,
            "expenses.kind",
            KindKey,
            [(SubmissionKinds.Text, "expenses.kind.text"), (SubmissionKinds.Photo, "expenses.kind.photo"), (RecordsStepCode, "expenses.kind.records")],
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [SubmissionKinds.Text] = TextStepCode,
                [SubmissionKinds.Photo] = PhotoStepCode,
                [RecordsStepCode] = RecordsStepCode,
            }),
        new ExpenseTextStep(submissions),
        new ReceiptPhotoStep(submissions),
        new RecordsStep(submissions),
    ];
}

/// <summary>
/// ✍️: what was bought and for how much, in one message (MTB S4). The text becomes a submission at once; the model
/// reads it in the background and the answer arrives as a card.
/// </summary>
internal sealed record ExpenseTextStep(SubmissionService Submissions) : UiStep(RecordFlow.TextStepCode, "expenses.text.title", RecordFlow.ObjectStepCode)
{
    public override StepInput Accepts => StepInput.Text;

    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Task.FromResult(new Screen(
            Where(context, ModuleCodes.Expenses, TitleKey),
            context.Text("expenses.text"),
            context.Text("expenses.text.next"))
        {
            Keyboard = new ScreenKeyboard([]),
        });
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (input.Text is not { Length: >= 2 } text)
        {
            return StepResult.Stay(context.Text("expenses.text.hint"));
        }

        if (await TooManyPendingAsync(context, Submissions, cancellationToken))
        {
            return StepResult.Stay(context.Text("expenses.hint.too_many_pending"));
        }

        await Submissions.SubmitAsync(context, SubmissionKinds.Text, input.MessageId, text, null, cancellationToken);
        return StepResult.Restart(RecordFlow.ObjectStepCode);
    }

    /// <summary>SECURITY §4: a person with <c>flood.pending_heavy_per_user</c> submissions in flight waits for the first before the next.</summary>
    internal static async Task<bool> TooManyPendingAsync(FlowContext context, SubmissionService submissions, CancellationToken cancellationToken)
    {
        int limit = context.Setting<int>(SubmissionService.PendingPerUserSetting);
        return limit > 0 && await submissions.PendingAsync(context.User.Id, cancellationToken) >= limit;
    }
}

/// <summary>
/// 📷: one photo of one printed receipt (MTB S5). The same photo a second time is refused here, before a byte is
/// downloaded (plan/13 §4 — the duplicate guard runs first); the caption travels with it as a hint for the model.
/// </summary>
internal sealed record ReceiptPhotoStep(SubmissionService Submissions) : UiStep(RecordFlow.PhotoStepCode, "expenses.photo.title", RecordFlow.ObjectStepCode)
{
    public override StepInput Accepts => StepInput.Photo;

    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Task.FromResult(new Screen(
            Where(context, ModuleCodes.Expenses, TitleKey),
            context.Text("expenses.photo"),
            context.Text("expenses.photo.next"))
        {
            Keyboard = new ScreenKeyboard([]),
        });
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        // One photo, as the hint says: an album arrives as one update with every page (the dispatcher's media-group
        // window), and until 2026-10-02 only its first page was read while the others vanished without a word —
        // so an album is refused.
        if (input.Photos is not { Count: 1 } photos)
        {
            return StepResult.Stay(context.Text("expenses.photo.hint"));
        }

        IncomingPhoto photo = photos[0];
        if (await Submissions.SeenBeforeAsync(photo.FileUniqueId, cancellationToken))
        {
            return StepResult.Stay(context.Text("expenses.photo.duplicate"));
        }

        if (await ExpenseTextStep.TooManyPendingAsync(context, Submissions, cancellationToken))
        {
            return StepResult.Stay(context.Text("expenses.hint.too_many_pending"));
        }

        await Submissions.SubmitAsync(context, SubmissionKinds.Photo, input.MessageId, input.Text, photo, cancellationToken);
        return StepResult.Restart(RecordFlow.ObjectStepCode);
    }
}

/// <summary>
/// 📋 Мої записи (plan/00 §5.1): what this person sent today, in this module, and ↩️ for what is still inside the
/// cancel window — as buttons of the step, one per submission, so a thumb never has to type a number.
/// </summary>
internal sealed record RecordsStep(SubmissionService Submissions) : UiStep(RecordFlow.RecordsStepCode, "expenses.records.title", null)
{
    private const string UndoAction = "undo";

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        IReadOnlyList<(Submission Submission, IReadOnlyList<ExpenseRecord> Records)> today = await Submissions.TodayAsync(context.User.Id, Formats.Today(context.Clock), cancellationToken);
        if (today.Count == 0)
        {
            return new Screen(Where(context, ModuleCodes.Expenses, TitleKey), context.Text("expenses.records.empty"))
            {
                Keyboard = new ScreenKeyboard([]),
            };
        }

        List<string> lines = [];
        List<ScreenOption> options = [];
        long total = 0;
        foreach ((Submission submission, IReadOnlyList<ExpenseRecord> records) in today)
        {
            IReadOnlyList<ExpenseRecord> written = [.. records.Where(static record => record.IsWritten)];
            string objectName = context.Objects.FindById(submission.ObjectId)?.Name ?? string.Empty;
            string state = written.Count > 0
                ? ProcessingStates.Done
                : records.Count > 0 ? ProcessingStates.Cancelled : State(submission.Status);
            lines.Add($"{ProcessingStates.Icon(state)} {Submissions.Cards.Summary(submission, written.Count > 0 ? written : records, objectName, context.Language)}");
            total += written.Sum(static record => record.AmountKop);

            if (written.Count > 0 && Submissions.CanUndo(context.User, submission.ObjectId, written))
            {
                options.Add(ScreenOption.Literal(
                    UndoAction + ":" + submission.Id.ToString(CultureInfo.InvariantCulture),
                    context.Text("expenses.records.undo", ExpenseCards.Reference(submission, context.Texts, context.Language))));
            }
        }

        lines.Add(context.Text("expenses.records.total", Formats.Money(total, context.Language)));

        return new Screen(
            Where(context, ModuleCodes.Expenses, TitleKey),
            context.Text("expenses.records.what"),
            context.Text("expenses.records.next", Submissions.CancelWindow(context.User.Id, context.Draft.ObjectId)))
        {
            Details = lines,
            Keyboard = ScreenKeyboard.Column(options),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (input.Button is not { } action || !action.StartsWith(UndoAction + ":", StringComparison.Ordinal)
            || !long.TryParse(action[(UndoAction.Length + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out long submissionId))
        {
            return StepResult.Stay(context.Text("expenses.records.hint"));
        }

        // Redraw, not Stay: the list is read again after the undo, so the record reads ↩️ скасовано and the day's
        // total is without it (Stay showed the screen rendered before the press — part 14's lesson, applied here on
        // 2026-10-02).
        string toast = await Submissions.UndoAsync(submissionId, context.User, null, cancellationToken);
        return StepResult.Redraw(toast);
    }

    /// <summary>An open submission's status as one of the nine states (plan/13 §4).</summary>
    internal static string State(string status) => status switch
    {
        SubmissionStatuses.Received => ProcessingStates.Received,
        SubmissionStatuses.Processing => ProcessingStates.Processing,
        SubmissionStatuses.NeedsConfirmation => ProcessingStates.NeedsYou,
        SubmissionStatuses.Written => ProcessingStates.Done,
        SubmissionStatuses.Cancelled => ProcessingStates.Cancelled,
        _ => ProcessingStates.Failed,
    };
}
