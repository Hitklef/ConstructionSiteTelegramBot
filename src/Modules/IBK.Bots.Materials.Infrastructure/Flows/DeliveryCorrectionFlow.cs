using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Ui;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Deliveries;

namespace IBK.Bots.Materials.Infrastructure.Flows;

/// <summary>
/// «✏️ Виправити» on a delivery card (plan/17 §10, 2026-10-07). Since the foreman no longer checks what was read, the
/// estimator is the only one who answers for a line — the ❓ the model could not place, a quantity or a price it
/// misread, a line it missed, a line that is not to be counted. The lines are many and the chat is narrow, so the
/// work is done on one page of the Mini App (<c>materials/delivery?d=</c>): every line with the request line it
/// belongs to, its quantity and price, and empty rows for what is missing. The page sends its values back here; the
/// chat shows what will be posted, and «✅ Провести» is one decision with a verdict per line. Nothing is written until
/// then — Core opens this flow from the card with the approval's id, as it opens every correction.
/// </summary>
public sealed class DeliveryCorrectionFlow(DeliveryService deliveries, IMiniAppLinks links) : IFlow
{
    public const string FlowCode = "materials.delivery_correction";

    public const string FormStepCode = "form";

    public const string ReviewStepCode = "review";

    /// <summary>The page's route; <c>?d=</c> names the document.</summary>
    public const string Route = "materials/delivery";

    /// <summary>What the page's form is called when it answers.</summary>
    public const string FormId = "delivery";

    /// <summary>The document the form is about, carried back hidden.</summary>
    public const string DeliveryField = "d";

    /// <summary>The estimator's comment.</summary>
    public const string CommentField = "c";

    /// <summary>The choice that says «не враховувати».</summary>
    public const string Excluded = "x";

    /// <summary>How many lines one form carries: Telegram hands back at most 4 KB (<see cref="MiniAppForm.MaxBytes"/>).</summary>
    public const int MaximumLines = 25;

    /// <summary>Empty rows for lines the model missed; all of them when it could not be reached.</summary>
    public const int SpareRows = 2;

    public const int SpareRowsWithoutLines = 6;

    /// <summary>What a comment may be: the column that keeps it is the approval's.</summary>
    public const int MaximumComment = 500;

    /// <summary>The longest name a typed-in line may have (the column of <c>delivery_items</c> allows more).</summary>
    public const int MaximumName = 200;

    private const string LinesKey = "correction_lines";

    private const string AddedKey = "correction_added";

    private const string CommentKey = "correction_comment";

    public string Code => FlowCode;

    public string ModuleCode => ModuleCodes.Materials;

    /// <summary>Never on a menu: Core starts it from a card.</summary>
    public string MenuKey => "materials.correction.title";

    /// <summary>The estimator's and the administrator's: the correction is the office's verdict, never the foreman's.</summary>
    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Office, RoleCodes.Admin];

    public IReadOnlyList<IStep> Steps { get; } =
    [
        new CorrectionFormStep(deliveries, links),
        new CorrectionReviewStep(deliveries),
    ];

    /// <summary>The fields of line <paramref name="index"/> (from 1) of the form.</summary>
    public static string LineField(int index) => "l" + Number(index);

    public static string ChoiceField(int index) => "r" + Number(index);

    public static string SubstitutionField(int index) => "s" + Number(index);

    public static string QtyField(int index) => "q" + Number(index);

    public static string PriceField(int index) => "p" + Number(index);

    /// <summary>The fields of empty row <paramref name="index"/> (from 1): a line the model missed.</summary>
    public static string NewNameField(int index) => "nn" + Number(index);

    public static string NewQtyField(int index) => "nq" + Number(index);

    public static string NewUnitField(int index) => "nu" + Number(index);

    public static string NewPriceField(int index) => "np" + Number(index);

    public static string NewChoiceField(int index) => "nr" + Number(index);

    public static string NewSubstitutionField(int index) => "ns" + Number(index);

    /// <summary>The approval this conversation is about, as Core put it in the draft.</summary>
    internal static long ApprovalId(FlowDraft draft) =>
        long.TryParse(draft.Get<string>(ApprovalFlowValues.ApprovalId), NumberStyles.None, CultureInfo.InvariantCulture, out long id) ? id : 0;

    /// <summary>The lines a correction is about: everything not struck off and not posted, in the document's order.</summary>
    internal static IReadOnlyList<DeliveryLine> Live(Delivery delivery) =>
        [.. delivery.Lines.Where(static line => line.Status is DeliveryLineStatuses.Pending or DeliveryLineStatuses.Question).OrderBy(static line => line.LineNo)];

    /// <summary>
    /// The lines the form shows, at most <see cref="MaximumLines"/>: when there are more, the ones nobody has answered
    /// yet come first, so a second form after «✏️ Ще раз» picks up where the first one stopped.
    /// </summary>
    internal static IReadOnlyList<DeliveryLine> OnForm(Delivery delivery, IReadOnlyDictionary<long, LineCorrection> corrections)
    {
        IReadOnlyList<DeliveryLine> live = Live(delivery);
        if (live.Count <= MaximumLines)
        {
            return live;
        }

        return
        [
            .. live
                .OrderBy(line => line.NeedsAnswer && !corrections.ContainsKey(line.Id) ? 0 : corrections.ContainsKey(line.Id) ? 2 : 1)
                .ThenBy(static line => line.LineNo)
                .Take(MaximumLines)
                .OrderBy(static line => line.LineNo),
        ];
    }

    /// <summary>What the estimator said about the lines so far, by line.</summary>
    internal static Dictionary<long, LineCorrection> Corrections(FlowDraft draft)
    {
        Dictionary<long, LineCorrection> corrections = [];
        foreach (string packed in draft.GetList<string>(LinesKey))
        {
            if (LineCorrection.Unpack(packed) is { } correction)
            {
                corrections[correction.LineId] = correction;
            }
        }

        return corrections;
    }

    /// <summary>The lines the estimator typed in, in the order of the form.</summary>
    internal static List<AddedLine> Added(FlowDraft draft) =>
        [.. draft.GetList<string>(AddedKey).Select(AddedLine.Unpack).OfType<AddedLine>()];

    internal static string? Comment(FlowDraft draft) => draft.Get<string>(CommentKey) is { Length: > 0 } comment ? comment : null;

    internal static void Save(FlowDraft draft, IReadOnlyDictionary<long, LineCorrection> corrections, IReadOnlyList<AddedLine> added, string? comment)
    {
        draft.SetList(LinesKey, corrections.Values.OrderBy(static correction => correction.LineId).Select(static correction => correction.Pack()));
        draft.SetList(AddedKey, added.Select(static line => line.Pack()));
        draft.Set(CommentKey, comment ?? string.Empty);
    }

    /// <summary>A form number for a person: «20», «12,5».</summary>
    internal static string Amount(decimal value) => value.ToString("0.###", CultureInfo.GetCultureInfo("uk-UA"));

    /// <summary>A price for the form: «152,50».</summary>
    internal static string Price(long kopecks) => (kopecks / 100m).ToString("0.00", CultureInfo.GetCultureInfo("uk-UA"));

    /// <summary>
    /// The decision the corrections add up to: a verdict per line — approved as it is, changed, or not counted — and
    /// one per typed-in line, which has no id yet and travels with a negative one (its place among the typed lines).
    /// Every change and refusal carries the estimator's comment, or a sentence saying who made it (plan/25 §4: a
    /// changed or refused line is owed a reason).
    /// </summary>
    internal static ApprovalDecision Decision(FlowContext context, Delivery delivery)
    {
        Dictionary<long, LineCorrection> corrections = Corrections(context.Draft);
        string? comment = Comment(context.Draft);
        List<ItemVerdict> items = [];
        foreach (DeliveryLine line in Live(delivery))
        {
            if (!corrections.TryGetValue(line.Id, out LineCorrection? correction))
            {
                items.Add(new ItemVerdict(line.Id, ItemVerdicts.Approve));
                continue;
            }

            if (correction.IsExcluded)
            {
                items.Add(new ItemVerdict(line.Id, ItemVerdicts.Reject, comment ?? context.Text("materials.correction.excluded.default")));
                continue;
            }

            Dictionary<string, string> changes = new(StringComparer.Ordinal);
            if (correction.RequestItemId is { } bound && (bound != line.RequestItemId || line.NeedsAnswer))
            {
                changes[DeliveryChanges.RequestItem] = bound.ToString(CultureInfo.InvariantCulture);
            }

            if (correction.Qty != line.Qty)
            {
                changes[DeliveryChanges.Qty] = correction.Qty.ToString(CultureInfo.InvariantCulture);
            }

            if (correction.PriceKop is { } price && price != line.PriceKop)
            {
                changes[DeliveryChanges.Price] = price.ToString(CultureInfo.InvariantCulture);
            }

            if (correction.IsSubstitution != line.IsSubstitution)
            {
                changes[DeliveryChanges.Substitution] = correction.IsSubstitution ? "1" : "0";
            }

            items.Add(changes.Count == 0
                ? new ItemVerdict(line.Id, ItemVerdicts.Approve)
                : new ItemVerdict(line.Id, ItemVerdicts.Change, comment ?? context.Text("materials.correction.comment.default"), changes));
        }

        int position = 0;
        foreach (AddedLine added in Added(context.Draft))
        {
            position--;
            Dictionary<string, string> changes = new(StringComparer.Ordinal)
            {
                [DeliveryChanges.Name] = added.Name,
                [DeliveryChanges.Qty] = added.Qty.ToString(CultureInfo.InvariantCulture),
                [DeliveryChanges.RequestItem] = added.RequestItemId.ToString(CultureInfo.InvariantCulture),
                [DeliveryChanges.Substitution] = added.IsSubstitution ? "1" : "0",
            };
            if (added.Unit is { Length: > 0 } unit)
            {
                changes[DeliveryChanges.Unit] = unit;
            }

            if (added.PriceKop is { } price)
            {
                changes[DeliveryChanges.Price] = price.ToString(CultureInfo.InvariantCulture);
            }

            items.Add(new ItemVerdict(position, ItemVerdicts.Change, comment ?? context.Text("materials.correction.added.default"), changes));
        }

        return new ApprovalDecision(ItemVerdicts.Approve, comment, items);
    }

    /// <summary>
    /// The approval is no longer this conversation's: another estimator was first — then say who, as a press on a
    /// decided card does — or the document moved on.
    /// </summary>
    internal static async Task<StepResult> GoneAsync(FlowContext context, DeliveryService deliveries, CancellationToken cancellationToken)
    {
        Approval? approval = await deliveries.ApprovalAsync(ApprovalId(context.Draft), cancellationToken);
        string text = approval is { IsOpen: false, DecidedBy: { } decider } && approval.Status != ApprovalStatuses.Cancelled
            ? context.Text("approval.already_decided", deliveries.AuthorName(decider))
            : context.Text("materials.correction.gone");
        return StepResult.Finish(new FlowResult(ProcessingStates.Failed, text));
    }

    private static string Number(int index) => index.ToString(CultureInfo.InvariantCulture);
}

/// <summary>What the estimator said one line is: a request line or «не враховувати», an analogue or not, how much, at what price.</summary>
/// <param name="LineId">The delivery line.</param>
/// <param name="Choice">A request line's id, or <see cref="DeliveryCorrectionFlow.Excluded"/>.</param>
/// <param name="IsSubstitution">An analogue of what was ordered.</param>
/// <param name="Qty">How much arrived.</param>
/// <param name="PriceKop">The unit price; <see langword="null"/> leaves the document's.</param>
public sealed record LineCorrection(long LineId, string Choice, bool IsSubstitution, decimal Qty, long? PriceKop)
{
    public bool IsExcluded => Choice == DeliveryCorrectionFlow.Excluded;

    public long? RequestItemId =>
        long.TryParse(Choice, NumberStyles.None, CultureInfo.InvariantCulture, out long id) ? id : null;

    internal string Pack() => string.Join(
        '\t',
        LineId.ToString(CultureInfo.InvariantCulture),
        Choice,
        IsSubstitution ? "1" : "0",
        Qty.ToString(CultureInfo.InvariantCulture),
        PriceKop?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);

    internal static LineCorrection? Unpack(string packed)
    {
        string[] fields = packed.Split('\t');
        return fields.Length == 5
            && long.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out long id)
            && decimal.TryParse(fields[3], NumberStyles.Number, CultureInfo.InvariantCulture, out decimal qty)
                ? new LineCorrection(
                    id,
                    fields[1],
                    fields[2] == "1",
                    qty,
                    long.TryParse(fields[4], NumberStyles.None, CultureInfo.InvariantCulture, out long price) ? price : null)
                : null;
    }
}

/// <summary>A line the model missed, typed in on the form.</summary>
/// <param name="Name">As the paper has it.</param>
/// <param name="Unit">In what; the request line's when not given.</param>
/// <param name="Qty">How much.</param>
/// <param name="PriceKop">The unit price, when given.</param>
/// <param name="RequestItemId">The request line it is counted against.</param>
/// <param name="IsSubstitution">An analogue of what was ordered.</param>
public sealed record AddedLine(string Name, string? Unit, decimal Qty, long? PriceKop, long RequestItemId, bool IsSubstitution)
{
    internal string Pack() => string.Join(
        '\t',
        Name.Replace('\t', ' '),
        (Unit ?? string.Empty).Replace('\t', ' '),
        Qty.ToString(CultureInfo.InvariantCulture),
        PriceKop?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
        RequestItemId.ToString(CultureInfo.InvariantCulture),
        IsSubstitution ? "1" : "0");

    internal static AddedLine? Unpack(string packed)
    {
        string[] fields = packed.Split('\t');
        return fields.Length == 6
            && fields[0].Length > 0
            && decimal.TryParse(fields[2], NumberStyles.Number, CultureInfo.InvariantCulture, out decimal qty)
            && long.TryParse(fields[4], NumberStyles.None, CultureInfo.InvariantCulture, out long requestItemId)
                ? new AddedLine(
                    fields[0],
                    fields[1].Length > 0 ? fields[1] : null,
                    qty,
                    long.TryParse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture, out long price) ? price : null,
                    requestItemId,
                    fields[5] == "1")
                : null;
    }
}

/// <summary>
/// The first screen: the document as it stands and the bottom-keyboard button that opens the form; what the form
/// sends back is read here, every value checked as if it had been typed (SECURITY §5), and kept in the draft.
/// </summary>
internal sealed record CorrectionFormStep(DeliveryService Deliveries, IMiniAppLinks Links)
    : UiStep(DeliveryCorrectionFlow.FormStepCode, "materials.correction.title", DeliveryCorrectionFlow.ReviewStepCode)
{
    private const string OpenAction = "open";

    public override StepInput Accepts => StepInput.Buttons | StepInput.WebAppData;

    public override async Task<StepResult?> EnterAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return await Deliveries.CorrectionSubjectAsync(DeliveryCorrectionFlow.ApprovalId(context.Draft), cancellationToken) is null
            ? await DeliveryCorrectionFlow.GoneAsync(context, Deliveries, cancellationToken)
            : null;
    }

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        Delivery? delivery = await Deliveries.CorrectionSubjectAsync(DeliveryCorrectionFlow.ApprovalId(context.Draft), cancellationToken);
        ScreenOption? open = delivery is null
            ? null
            : Links.KeyboardButton(
                OpenAction,
                context.Text("materials.correction.open"),
                MiniAppRoutes.With(DeliveryCorrectionFlow.Route, DeliveryCorrectionFlow.DeliveryField, delivery.Id));

        List<string> details = delivery is null
            ? []
            : [.. Deliveries.Cards.Differences(
                delivery,
                await Deliveries.RequestNumberAsync(delivery, cancellationToken),
                await Deliveries.OrderedNamesAsync(delivery, cancellationToken),
                context.Language)];
        if (open is null)
        {
            details.Add(context.Text("materials.correction.no_app"));
        }

        return new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text("materials.correction.what", delivery?.PublicId ?? string.Empty),
            context.Text("materials.correction.next"))
        {
            Details = details,
            Keyboard = open is null ? new ScreenKeyboard([]) : new ScreenKeyboard([[open]]),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (await Deliveries.CorrectionSubjectAsync(DeliveryCorrectionFlow.ApprovalId(context.Draft), cancellationToken) is not { } delivery)
        {
            return await DeliveryCorrectionFlow.GoneAsync(context, Deliveries, cancellationToken);
        }

        if (input.WebAppData is not { } sent)
        {
            return StepResult.Stay(context.Text("materials.correction.hint"));
        }

        if (MiniAppFormAnswer.Parse(sent.Data) is not { } answer
            || answer.Form != DeliveryCorrectionFlow.FormId
            || answer.Text(DeliveryCorrectionFlow.DeliveryField) != delivery.Id.ToString(CultureInfo.InvariantCulture))
        {
            return StepResult.Stay(context.Text("materials.correction.unreadable"));
        }

        IReadOnlyList<DeliveryLineOption> options = await Deliveries.LineOptionsAsync(delivery, cancellationToken);
        HashSet<long> allowed = [.. options.Select(static option => option.RequestItemId)];
        Dictionary<long, DeliveryLine> live = DeliveryCorrectionFlow.Live(delivery).ToDictionary(static line => line.Id);
        Dictionary<long, LineCorrection> corrections = DeliveryCorrectionFlow.Corrections(context.Draft);
        List<string> errors = [];

        for (int index = 1; answer.Has(DeliveryCorrectionFlow.LineField(index)); index++)
        {
            if (!long.TryParse(answer.Text(DeliveryCorrectionFlow.LineField(index)), NumberStyles.None, CultureInfo.InvariantCulture, out long lineId)
                || !live.TryGetValue(lineId, out DeliveryLine? line))
            {
                // A line struck off or posted meanwhile, or a value nobody's page would send: not this form's to change.
                continue;
            }

            string label = line.NameInDoc;
            string position = line.LineNo.ToString(CultureInfo.InvariantCulture);
            string choice = answer.Text(DeliveryCorrectionFlow.ChoiceField(index)) ?? string.Empty;
            bool known = choice == DeliveryCorrectionFlow.Excluded
                || (long.TryParse(choice, NumberStyles.None, CultureInfo.InvariantCulture, out long bound) && allowed.Contains(bound));
            if (!known)
            {
                errors.Add(context.Text("materials.correction.err.choice", position, label));
                continue;
            }

            if (!RequestText.TryQuantity(answer.Text(DeliveryCorrectionFlow.QtyField(index)), out decimal qty) || qty <= 0)
            {
                errors.Add(context.Text("materials.correction.err.qty", position, label));
                continue;
            }

            if (!TryPrice(answer.Text(DeliveryCorrectionFlow.PriceField(index)), out long? price))
            {
                errors.Add(context.Text("materials.correction.err.price", position, label));
                continue;
            }

            corrections[line.Id] = new LineCorrection(line.Id, choice, answer.Flag(DeliveryCorrectionFlow.SubstitutionField(index)), qty, price);
        }

        List<AddedLine> added = [];
        for (int index = 1; answer.Has(DeliveryCorrectionFlow.NewNameField(index)); index++)
        {
            string? name = answer.Text(DeliveryCorrectionFlow.NewNameField(index));
            string? amount = answer.Text(DeliveryCorrectionFlow.NewQtyField(index));
            string? choice = answer.Text(DeliveryCorrectionFlow.NewChoiceField(index));
            string? written = answer.Text(DeliveryCorrectionFlow.NewPriceField(index));
            if (name is null && amount is null && choice is null && written is null)
            {
                continue;
            }

            string row = index.ToString(CultureInfo.InvariantCulture);
            if (name is null || name.Length > DeliveryCorrectionFlow.MaximumName
                || !RequestText.TryQuantity(amount, out decimal qty) || qty <= 0
                || !long.TryParse(choice, NumberStyles.None, CultureInfo.InvariantCulture, out long bound) || !allowed.Contains(bound)
                || !TryPrice(written, out long? price))
            {
                errors.Add(context.Text("materials.correction.err.new", row));
                continue;
            }

            string? unit = answer.Text(DeliveryCorrectionFlow.NewUnitField(index));
            added.Add(new AddedLine(name, unit is { Length: <= 32 } ? unit : null, qty, price, bound, answer.Flag(DeliveryCorrectionFlow.NewSubstitutionField(index))));
        }

        string? comment = answer.Text(DeliveryCorrectionFlow.CommentField);
        if (comment is { Length: > DeliveryCorrectionFlow.MaximumComment })
        {
            errors.Add(context.Text("materials.correction.err.comment", DeliveryCorrectionFlow.MaximumComment.ToString(CultureInfo.InvariantCulture)));
        }

        if (errors.Count > 0)
        {
            return StepResult.Stay(context.Text("materials.correction.errors", string.Join("\n", errors)));
        }

        DeliveryCorrectionFlow.Save(context.Draft, corrections, added, comment);
        return Advance();
    }

    /// <summary>A price as a person writes it — «152,50», «1 200» — or blank for the document's own; false for anything else.</summary>
    private static bool TryPrice(string? written, out long? price)
    {
        price = null;
        if (written is null)
        {
            return true;
        }

        if (ResourceSheet.Number(written) is not { } value || value < 0 || value > 100_000_000m)
        {
            return false;
        }

        price = (long)Math.Round(value * 100m, MidpointRounding.AwayFromZero);
        return true;
    }
}

/// <summary>
/// What will be posted, line by line — bound, changed, not counted, typed in — with the total, and «✅ Провести» as
/// the one decision; «✏️ Ще раз» goes back to the form, which opens with what was sent.
/// </summary>
internal sealed record CorrectionReviewStep(DeliveryService Deliveries)
    : UiStep(DeliveryCorrectionFlow.ReviewStepCode, "materials.correction.title", null)
{
    private const string ConfirmAction = "ok";

    private const string AgainAction = "again";

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        Delivery? delivery = await Deliveries.CorrectionSubjectAsync(DeliveryCorrectionFlow.ApprovalId(context.Draft), cancellationToken);
        return new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text("materials.correction.review", delivery?.PublicId ?? string.Empty),
            context.Text("materials.correction.review.next"))
        {
            Details = delivery is null ? [] : await SummaryAsync(context, delivery, cancellationToken),
            Keyboard = ScreenKeyboard.Pairs(
            [
                context.Option(ConfirmAction, "materials.correction.confirm"),
                context.Option(AgainAction, "materials.correction.again"),
            ]),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (await Deliveries.CorrectionSubjectAsync(DeliveryCorrectionFlow.ApprovalId(context.Draft), cancellationToken) is not { } delivery)
        {
            return await DeliveryCorrectionFlow.GoneAsync(context, Deliveries, cancellationToken);
        }

        if (input.IsButton(AgainAction))
        {
            return StepResult.Next(DeliveryCorrectionFlow.FormStepCode);
        }

        if (!input.IsButton(ConfirmAction))
        {
            return StepResult.Stay(context.Text("materials.correction.review.hint"));
        }

        Result<Approval> decided = await Deliveries.DecideAsync(
            DeliveryCorrectionFlow.ApprovalId(context.Draft),
            DeliveryCorrectionFlow.Decision(context, delivery),
            context.User.Id,
            cancellationToken);

        if (!decided.TryGet(out Approval? approval))
        {
            // The module's own refusal (a ❓ still open, no lines, no price) is something to fix on the form, not the end.
            return decided.Error!.Code switch
            {
                ApprovalErrors.Refused => StepResult.Stay(decided.Error.Detail),
                ApprovalErrors.AlreadyDecided => StepResult.Finish(new FlowResult(ProcessingStates.Failed, context.Text("approval.already_decided", decided.Error.Detail))),
                _ => StepResult.Finish(new FlowResult(ProcessingStates.Failed, context.Text("approval.refused"))),
            };
        }

        Delivery now = await Deliveries.FindAsync(delivery.Id, cancellationToken) ?? delivery;
        string key = approval.Status switch
        {
            ApprovalStatuses.Rejected => "materials.correction.done.rejected",
            ApprovalStatuses.Corrected => "materials.correction.done.corrected",
            _ => "materials.correction.done",
        };
        return StepResult.Finish(new FlowResult(ProcessingStates.Done, context.Text(key, now.PublicId), context.Text("materials.correction.done.next"))
        {
            Details = Deliveries.Cards.Differences(
                now,
                await Deliveries.RequestNumberAsync(now, cancellationToken),
                await Deliveries.OrderedNamesAsync(now, cancellationToken),
                context.Language),
            SubjectType = MaterialsSubjects.Delivery,
            SubjectId = now.Id,
        });
    }

    /// <summary>Every line as it will be posted, and what they come to.</summary>
    private async Task<IReadOnlyList<string>> SummaryAsync(FlowContext context, Delivery delivery, CancellationToken cancellationToken)
    {
        Dictionary<long, LineCorrection> corrections = DeliveryCorrectionFlow.Corrections(context.Draft);
        Dictionary<long, DeliveryLineOption> options = (await Deliveries.LineOptionsAsync(delivery, cancellationToken)).ToDictionary(static option => option.RequestItemId);
        List<string> summary = [];
        long total = 0;
        foreach (DeliveryLine line in DeliveryCorrectionFlow.Live(delivery))
        {
            corrections.TryGetValue(line.Id, out LineCorrection? correction);
            if (correction?.IsExcluded == true)
            {
                summary.Add(context.Text("materials.correction.line.excluded", line.NameInDoc, Amount(context, line.Qty, line.Unit, line.PriceKop)));
                continue;
            }

            long? bound = correction?.RequestItemId ?? line.RequestItemId;
            decimal qty = correction?.Qty ?? line.Qty;
            long? price = correction?.PriceKop ?? line.PriceKop;
            bool substitution = correction?.IsSubstitution ?? line.IsSubstitution;
            if (bound is null || (line.NeedsAnswer && correction?.RequestItemId is null))
            {
                summary.Add(context.Text("materials.correction.line.open", line.NameInDoc, Amount(context, qty, line.Unit, price)));
                continue;
            }

            bool changed = correction is not null
                && (correction.RequestItemId != line.RequestItemId || correction.Qty != line.Qty || (correction.PriceKop is { } given && given != line.PriceKop) || correction.IsSubstitution != line.IsSubstitution);
            total += price is { } each ? DeliveryService.Money.Sum(each, qty) : 0;
            summary.Add(context.Text(
                changed ? "materials.correction.line.changed" : "materials.correction.line.ok",
                line.NameInDoc,
                Amount(context, qty, line.Unit, price),
                Target(context, options, bound.Value, substitution)));
        }

        foreach (AddedLine added in DeliveryCorrectionFlow.Added(context.Draft))
        {
            total += added.PriceKop is { } each ? DeliveryService.Money.Sum(each, added.Qty) : 0;
            string? unit = added.Unit ?? (options.TryGetValue(added.RequestItemId, out DeliveryLineOption? option) ? option.Unit : null);
            summary.Add(context.Text(
                "materials.correction.line.added",
                added.Name,
                Amount(context, added.Qty, unit, added.PriceKop),
                Target(context, options, added.RequestItemId, added.IsSubstitution)));
        }

        if (summary.Count == 0)
        {
            summary.Add(context.Text("materials.review.no_lines"));
        }

        if (total > 0)
        {
            summary.Add(context.Text("materials.correction.total", Formats.Money(total, context.Language)));
        }

        if (DeliveryCorrectionFlow.Comment(context.Draft) is { } comment)
        {
            summary.Add(context.Text("materials.correction.comment", comment));
        }

        return summary;
    }

    /// <summary>«20 мішок × 250,00 ₴»; the price only when there is one.</summary>
    private static string Amount(FlowContext context, decimal qty, string? unit, long? price)
    {
        string amount = RequestCards.Amount(qty, context.Language) + (unit is { Length: > 0 } ? " " + unit : string.Empty);
        return price is { } each ? amount + " × " + Formats.Money(each, context.Language) : amount;
    }

    /// <summary>«SON-00001 · Цемент М500», with « (заміна)» for an analogue.</summary>
    private static string Target(FlowContext context, Dictionary<long, DeliveryLineOption> options, long requestItemId, bool substitution)
    {
        string target = options.TryGetValue(requestItemId, out DeliveryLineOption? option)
            ? option.RequestPublicId + " · " + option.Name
            : "#" + requestItemId.ToString(CultureInfo.InvariantCulture);
        return substitution ? target + context.Text("materials.correction.substitution") : target;
    }
}
