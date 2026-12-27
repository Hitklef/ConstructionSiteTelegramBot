using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Ui;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Deliveries;

namespace IBK.Bots.Materials.Infrastructure.Flows;

/// <summary>
/// «📄 Накладна» (plan/16 §4): the request the paper belongs to, the photograph, and the card that says what happens
/// to it. The one thing this conversation must get right is that it ends quickly — the foreman is standing next to a
/// lorry — so everything it can decide without asking, it decides: a foreman with one object and one open request
/// sends a delivery note in two taps and a photo.
///
/// It is a branch of <see cref="RequestFlow"/> rather than a flow of its own. A step can only move inside its flow —
/// starting another one needs <c>ConversationEngine.StartFlowAsync</c>, which only a callback handler may call — and
/// a module has one menu button, so both of this module's conversations hang off one action step. That is the same
/// decision part 15 took for the sub-menu, and it is what keeps the path three taps long.
/// </summary>
public static class InvoiceSteps
{
    /// <summary>What <c>confirm.invoice</c> is about (plan/05 §4): the setting is named after the thing, not the flow.</summary>
    public const string PolicyFlow = "invoice";

    public const string RequestStepCode = "invoice_request";

    public const string PhotoStepCode = "invoice_photo";

    /// <summary>«Як передати?» — the photo or the form (plan/16 §11); only where the Mini App is published.</summary>
    public const string WayStepCode = "invoice_way";

    public const string ItemStepCode = "invoice_item";

    public const string QuantityStepCode = "invoice_qty";

    public const string ConfirmStepCode = "invoice_confirm";

    /// <summary>The request the paper was attached to; empty means «без заявки».</summary>
    public const string RequestKey = "delivery_request";

    /// <summary>The request line «без документа» is about.</summary>
    public const string ItemKey = "delivery_item";

    /// <summary>How much of it arrived.</summary>
    public const string QuantityKey = "delivery_qty";

    /// <summary>The pages, as <c>file_id\tfile_unique_id</c> — ids, never bytes (plan/08 §8).</summary>
    public const string PagesKey = "delivery_pages";

    /// <summary>📦 Без заявки: the paper belongs to nothing anybody asked for.</summary>
    public const string Unrequested = "none";

    /// <summary>The steps <see cref="RequestFlow"/> adds for this half of the module.</summary>
    public static IReadOnlyList<IStep> Steps(DeliveryService deliveries, RequestService requests, PolicyGate policy, IMiniAppLinks links) =>
    [
        new RequestPickStep(deliveries, requests, links),
        new DeliveryWayStep(deliveries, links),
        new InvoicePhotoStep(deliveries),
        new DeliveredItemStep(requests),
        new DeliveredQuantityStep(),
        new ConfirmStep(
            ConfirmStepCode,
            ModuleCodes.Materials,
            context => Summary(context, deliveries),
            (context, cancellationToken) => CompleteAsync(context, deliveries, cancellationToken),
            RequestStepCode,
            policy,
            PolicyFlow),
    ];

    /// <summary>The pages the photo step collected, unpacked.</summary>
    public static IReadOnlyList<IncomingPhoto> Pages(FlowContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        List<IncomingPhoto> pages = [];
        foreach (string packed in context.Draft.GetList<string>(PagesKey))
        {
            string[] fields = packed.Split('\t');
            if (fields.Length == 2)
            {
                pages.Add(new IncomingPhoto(fields[0], fields[1], 0, 0, 0));
            }
        }

        return pages;
    }

    public static void Pages(FlowContext context, IReadOnlyList<IncomingPhoto> photos)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(photos);

        context.Draft.SetList(PagesKey, photos.Select(static photo => photo.FileId + "\t" + photo.FileUniqueId));
    }

    /// <summary>The request the flow is about, or <see langword="null"/> for «без заявки» and for «без документа».</summary>
    public static long? RequestId(FlowContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        return context.Draft.Get<string>(RequestKey) is { Length: > 0 } value
            && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long id)
            ? id
            : null;
    }

    /// <summary>The card: what is being sent, where, and what the office will do with it.</summary>
    private static IReadOnlyList<string> Summary(FlowContext context, DeliveryService deliveries)
    {
        string where = context.Site?.Name ?? deliveries.ObjectName(context.Draft.ObjectId ?? 0);
        if (context.Draft.Get<string>(ItemKey) is { Length: > 0 })
        {
            return
            [
                context.Text("materials.card.where", where),
                context.Text(
                    "materials.invoice.card.words",
                    context.Draft.Get<string>(ItemKey + "_name") ?? string.Empty,
                    context.Draft.Get<string>(QuantityKey) ?? string.Empty,
                    context.Draft.Get<string>(ItemKey + "_unit") ?? string.Empty),
            ];
        }

        return
        [
            context.Text("materials.card.where", where),
            context.Draft.Get<string>(RequestKey) is { Length: > 0 } and not Unrequested
                ? context.Text("materials.invoice.card.request", context.Draft.Get<string>(RequestKey + "_name") ?? string.Empty)
                : context.Text("materials.invoice.card.unrequested"),
            context.Text("materials.invoice.card.pages", Pages(context).Count.ToString(CultureInfo.InvariantCulture)),
        ];
    }

    /// <summary>
    /// «✅ Надіслати» under the photos (plan/16 §10): one submission of every page collected. Its acknowledgement —
    /// «📥 Прийняв накладну…», redrawn later with what became of it — is the one message the foreman gets, so the flow
    /// that calls this ends without a result of its own.
    /// </summary>
    internal static Task<Delivery> SubmitPhotosAsync(FlowContext context, DeliveryService deliveries, CancellationToken cancellationToken) =>
        deliveries.SubmitAsync(context, RequestId(context), DeliverySources.Invoice, Pages(context), cancellationToken);

    /// <summary>✅ on the by-words card: the document is created here and nowhere else.</summary>
    internal static async Task<FlowResult> CompleteAsync(FlowContext context, DeliveryService deliveries, CancellationToken cancellationToken)
    {
        if (context.Draft.Get<string>(ItemKey) is { Length: > 0 } item
            && long.TryParse(item, NumberStyles.None, CultureInfo.InvariantCulture, out long requestItemId)
            && decimal.TryParse(context.Draft.Get<string>(QuantityKey), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal qty))
        {
            Delivery byWords = await deliveries.SubmitWordsAsync(context, requestItemId, qty, cancellationToken);
            return deliveries.Cards.Sent(byWords, context.Language);
        }

        Delivery delivery = await SubmitPhotosAsync(context, deliveries, cancellationToken);
        return new FlowResult(
            ProcessingStates.Received,
            context.Text("materials.invoice.accepted", delivery.PublicId),
            context.Text("materials.invoice.accepted.next"))
        {
            SubjectType = MaterialsSubjects.Delivery,
            SubjectId = delivery.Id,
        };
    }
}

/// <summary>
/// Which request this paper belongs to (plan/16 §4). The foreman's own open requests for this object are the
/// buttons, newest first, each naming the number and what it asked for; «📦 Без заявки» is offered only where the
/// office allows it. «✍️ Без документа» — a lorry that arrived without paper still arrived — is there where the Mini
/// App is not published; with it, the form of plan/16 §11 is the way, offered by the step after this one.
/// </summary>
internal sealed record RequestPickStep(DeliveryService Deliveries, RequestService Requests, IMiniAppLinks Links)
    : UiStep(InvoiceSteps.RequestStepCode, "materials.invoice.request.title", InvoiceSteps.WayStepCode)
{
    /// <summary>Long enough to recognise the request, short enough for one line on a phone (plan/16 §4).</summary>
    public const int MaximumItems = 40;

    private const string WordsAction = "words";

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        long objectId = context.Draft.ObjectId ?? 0;
        List<ScreenOption> options = [];
        foreach (Request request in await OpenAsync(context, cancellationToken))
        {
            options.Add(ScreenOption.Literal(
                request.Id.ToString(CultureInfo.InvariantCulture),
                context.Text("materials.invoice.request.one", request.PublicId, Items(request))));
        }

        if (Deliveries.AllowsUnrequestedFor(context.User.Id, context.Draft.ObjectId))
        {
            options.Add(context.Option(InvoiceSteps.Unrequested, "materials.invoice.request.none"));
        }

        // With the app the form is the way to say what arrived without a paper (plan/16 §11); without it, one line typed.
        if (!Links.IsPublished)
        {
            options.Add(context.Option(WordsAction, "materials.invoice.request.words"));
        }

        return new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text("materials.invoice.request", Requests.ObjectName(objectId)),
            context.Text("materials.invoice.request.next"))
        {
            Keyboard = ScreenKeyboard.Column(options),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (input.Button is not { Length: > 0 } action)
        {
            return StepResult.Stay(context.Text("materials.invoice.request.hint"));
        }

        if (action == WordsAction && !Links.IsPublished)
        {
            context.Draft.Set(InvoiceSteps.RequestKey, string.Empty);
            return StepResult.Next(InvoiceSteps.ItemStepCode);
        }

        if (action == InvoiceSteps.Unrequested)
        {
            if (!Deliveries.AllowsUnrequestedFor(context.User.Id, context.Draft.ObjectId))
            {
                return StepResult.Stay(context.Text("materials.invoice.request.hint"));
            }

            context.Draft.Set(InvoiceSteps.RequestKey, InvoiceSteps.Unrequested);
            context.Draft.Remove(InvoiceSteps.RequestKey + "_name");
            return Advance();
        }

        // A number that is not one of this foreman's own open requests is not a request at all (SECURITY §3).
        if (!long.TryParse(action, NumberStyles.None, CultureInfo.InvariantCulture, out long requestId)
            || (await OpenAsync(context, cancellationToken)).FirstOrDefault(request => request.Id == requestId) is not { } chosen)
        {
            return StepResult.Stay(context.Text("materials.invoice.request.hint"));
        }

        context.Draft.Set(InvoiceSteps.RequestKey, action);
        context.Draft.Set(InvoiceSteps.RequestKey + "_name", chosen.PublicId);
        return Advance();
    }

    /// <summary>This foreman's requests of this object that a delivery can still arrive against.</summary>
    private async Task<IReadOnlyList<Request>> OpenAsync(FlowContext context, CancellationToken cancellationToken)
    {
        // A request closed by hand is not waiting for anything any more (plan/15 §10): only a line nobody closed
        // keeps it on this list.
        IReadOnlyList<Request> all = await Requests.OfObjectAsync(context.Draft.ObjectId ?? 0, context.User.Id, cancellationToken);
        return
        [
            .. all.Where(static request => RequestStatuses.IsOpenForDelivery(request.Status)
                && request.Items.Any(static item => item.ClosedAt is null && RequestStatuses.IsOpenForDelivery(item.Status))),
        ];
    }

    /// <summary>What the request asked for, abbreviated to one line.</summary>
    private static string Items(Request request)
    {
        string names = string.Join(", ", request.Items.Where(static item => item.Status != RequestStatuses.Rejected).Select(static item => item.Name));
        return names.Length <= MaximumItems ? names : names[..MaximumItems].TrimEnd() + "…";
    }
}

/// <summary>
/// «Як передати?» (plan/16 §11): «📷 Фото» goes on to the photographs as before; «📝 Вказати позиції» is a keyboard
/// web_app button to «📦 Що прийшло», whose answer comes back here and becomes the document — posted on its own
/// when every line is the request's and priced, the estimator's otherwise. Where the app is not published the step
/// is not seen: it goes straight to the photographs, which is what the request step always led to.
/// </summary>
internal sealed record DeliveryWayStep(DeliveryService Deliveries, IMiniAppLinks Links)
    : UiStep(InvoiceSteps.WayStepCode, "materials.invoice.way.title", InvoiceSteps.PhotoStepCode)
{
    private const string PhotoAction = "photo";

    private const string FormAction = "form";

    public override StepInput Accepts => StepInput.Buttons | StepInput.WebAppData;

    public override Task<StepResult?> EnterAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Task.FromResult<StepResult?>(Links.IsPublished ? null : StepResult.Next(InvoiceSteps.PhotoStepCode));
    }

    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        long objectId = context.Draft.ObjectId ?? 0;
        long? requestId = InvoiceSteps.RequestId(context);
        List<ScreenOption> options = [context.Option(PhotoAction, "materials.invoice.way.photo")];
        if (Links.KeyboardButton(FormAction, context.Text("materials.invoice.way.form"), MiniApp.DeliveryPickerPage.RouteFor(objectId, requestId), "materials.invoice.way.form") is { } form)
        {
            options.Add(form);
        }

        return Task.FromResult(new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text("materials.invoice.way", context.Draft.Get<string>(InvoiceSteps.RequestKey + "_name") is { Length: > 0 } number ? number : context.Text("materials.invoice.way.unrequested")),
            context.Text("materials.invoice.way.next"))
        {
            Keyboard = ScreenKeyboard.Pairs(options),
        });
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (input.WebAppData is { } sent)
        {
            return await FormAsync(context, sent.Data, cancellationToken);
        }

        return input.Button switch
        {
            PhotoAction => Advance(),
            // The caption typed by hand where the app is there: the button is the way, and the page is the form.
            FormAction => StepResult.Stay(context.Text("materials.invoice.way.hint")),
            _ => StepResult.Stay(context.Text("materials.invoice.way.hint")),
        };
    }

    /// <summary>The form's answer: read as a claim, checked and written by the service, said in one line here.</summary>
    private async Task<StepResult> FormAsync(FlowContext context, string? data, CancellationToken cancellationToken)
    {
        if (MiniAppFormAnswer.Parse(data) is not { } answer || answer.Form != MiniApp.DeliveryPickerPage.FormId)
        {
            return StepResult.Stay(context.Text("materials.invoice.way.unreadable"));
        }

        (IReadOnlyList<DeliveryFormPick> picks, IReadOnlyList<DeliveryFormLine> extra) = Read(answer);
        DeliveryFormOutcome outcome = await Deliveries.SubmitFormAsync(context, InvoiceSteps.RequestId(context), picks, extra, cancellationToken);
        if (outcome.Problem is { } problem)
        {
            return StepResult.Stay(problem);
        }

        // The posting or the acknowledgement is the message (plan/16 §10): the flow ends without a result of its own.
        return new StepResult(StepOutcome.Finish);
    }

    /// <summary>
    /// «sheet» = «itemId:qty;…» and «off» = one row per line — «name qty unit», a tab, the money in kopecks, a tab,
    /// the «замість» item id. A pair that is not two numbers is dropped here and refused by the service's count.
    /// </summary>
    internal static (IReadOnlyList<DeliveryFormPick> Picks, IReadOnlyList<DeliveryFormLine> Extra) Read(MiniAppFormAnswer answer)
    {
        List<DeliveryFormPick> picks = [];
        foreach (string pair in (answer.Text(MiniApp.DeliveryPickerPage.LinesField) ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] parts = pair.Split(':');
            if (parts.Length == 2
                && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out long itemId)
                && RequestText.TryQuantity(parts[1], out decimal qty))
            {
                picks.Add(new DeliveryFormPick(itemId, qty));
            }
        }

        List<DeliveryFormLine> extra = [];
        foreach (string row in (answer.Text(MiniApp.DeliveryPickerPage.OffField) ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] fields = row.Split('\t');
            (string name, decimal qty, string? unit) = RequestText.ReadWritten(fields[0]);
            long? sum = fields.Length > 1 && long.TryParse(fields[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long kop) ? kop : null;
            long? instead = fields.Length > 2 && long.TryParse(fields[2].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long item) ? item : null;
            extra.Add(new DeliveryFormLine(name, qty, unit ?? "шт", sum, instead));
        }

        return (picks, extra);
    }
}

/// <summary>
/// The photographs (plan/16 §10, 2026-10-07): one or several — an album, or one photo after another — of one
/// delivery note or of several, gathered until «✅ Надіслати». They make one submission, read in one go, and one
/// card for the estimator. Every page is checked against everything sent before, before a byte is downloaded, and
/// there is a ceiling (<c>materials.invoice_max_pages</c>) so that a camera roll sent by mistake is not a document.
/// </summary>
internal sealed record InvoicePhotoStep(DeliveryService Deliveries)
    : UiStep(InvoiceSteps.PhotoStepCode, "materials.invoice.photo.title", InvoiceSteps.ConfirmStepCode)
{
    /// <summary>The setting that bounds one submission (plan/05 catalogue).</summary>
    public const string MaximumPagesSetting = "materials.invoice_max_pages";

    /// <summary>What a setting that is not a positive number means.</summary>
    public const int DefaultMaximumPages = 10;

    private const string SendAction = "send";

    private const string ClearAction = "clear";

    public override StepInput Accepts => StepInput.Photo;

    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        int pages = InvoiceSteps.Pages(context).Count;
        string where = Where(context, ModuleCodes.Materials, TitleKey);
        if (pages == 0)
        {
            return Task.FromResult(new Screen(where, context.Text("materials.invoice.photo"), context.Text("materials.invoice.photo.next"))
            {
                Keyboard = new ScreenKeyboard([]),
            });
        }

        string count = pages.ToString(CultureInfo.InvariantCulture);
        return Task.FromResult(new Screen(where, context.Text("materials.invoice.photo.more", count), context.Text("materials.invoice.photo.next"))
        {
            Keyboard = ScreenKeyboard.Pairs(
            [
                context.Option(SendAction, "materials.invoice.photo.send", count),
                context.Option(ClearAction, "materials.invoice.photo.clear"),
            ]),
        });
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        List<IncomingPhoto> pages = [.. InvoiceSteps.Pages(context)];
        if (input.IsButton(SendAction) && pages.Count > 0)
        {
            // The acknowledgement is the answer; a result of the flow on top of it would be the same news twice, so the
            // flow ends without one and the menu follows (until 2026-10-07 the foreman got «Накладну прийнято» twice).
            await InvoiceSteps.SubmitPhotosAsync(context, Deliveries, cancellationToken);
            return new StepResult(StepOutcome.Finish);
        }

        if (input.IsButton(ClearAction))
        {
            InvoiceSteps.Pages(context, []);
            return StepResult.Redraw();
        }

        if (input.Photos is not { Count: > 0 } photos)
        {
            return StepResult.Stay(context.Text(pages.Count == 0 ? "materials.invoice.photo.hint" : "materials.invoice.photo.more.hint"));
        }

        // SECURITY §4: a full buffer is said here, not discovered halfway through a download.
        if (!Deliveries.CheckStorage().IsSuccess)
        {
            return StepResult.Stay(context.Text("materials.invoice.photo.storage"));
        }

        // Every page, not only the first: the same photograph is the same document whichever message carried it.
        foreach (IncomingPhoto photo in photos)
        {
            if (await Deliveries.PageOwnerAsync(photo.FileUniqueId, cancellationToken) is { } already)
            {
                return StepResult.Stay(context.Text("materials.invoice.photo.duplicate", already.PublicId));
            }
        }

        int limit = context.Setting<int>(MaximumPagesSetting) is > 0 and var configured ? configured : DefaultMaximumPages;
        List<IncomingPhoto> added = [.. photos.Where(photo => !pages.Exists(page => page.FileUniqueId == photo.FileUniqueId))];
        if (pages.Count + added.Count > limit)
        {
            return StepResult.Stay(context.Text("materials.invoice.photo.limit", limit.ToString(CultureInfo.InvariantCulture)));
        }

        pages.AddRange(added);
        InvoiceSteps.Pages(context, pages);
        return StepResult.Redraw();
    }
}

/// <summary>
/// «✍️ Без документа», step one (plan/16 §4): which of the things this object is still waiting for arrived. The
/// buttons are the open lines themselves, oldest order first, so nobody types a position number at a gate.
/// </summary>
internal sealed record DeliveredItemStep(RequestService Requests)
    : UiStep(InvoiceSteps.ItemStepCode, "materials.invoice.item.title", InvoiceSteps.QuantityStepCode)
{
    /// <summary>More than this on one screen is a list nobody reads; the rest arrive with a document.</summary>
    public const int MaximumOptions = 12;

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        IReadOnlyList<OpenRequestItem> open = await OpenAsync(context, cancellationToken);
        List<ScreenOption> options = [.. open.Select(item => ScreenOption.Literal(
            item.Id.ToString(CultureInfo.InvariantCulture),
            context.Text("materials.invoice.item.one", item.Name, RequestCards.Amount(item.QtyLeft, context.Language), item.Unit)))];

        return new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text(options.Count > 0 ? "materials.invoice.item" : "materials.invoice.item.empty"),
            context.Text("materials.invoice.item.next"))
        {
            Keyboard = ScreenKeyboard.Column(options),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (input.Button is not { Length: > 0 } action
            || !long.TryParse(action, NumberStyles.None, CultureInfo.InvariantCulture, out long itemId)
            || (await OpenAsync(context, cancellationToken)).FirstOrDefault(item => item.Id == itemId) is not { } chosen)
        {
            return StepResult.Stay(context.Text("materials.invoice.item.hint"));
        }

        context.Draft.Set(InvoiceSteps.ItemKey, action);
        context.Draft.Set(InvoiceSteps.ItemKey + "_name", chosen.Name);
        context.Draft.Set(InvoiceSteps.ItemKey + "_unit", chosen.Unit);
        context.Draft.Set(InvoiceSteps.ItemKey + "_left", RequestCards.Amount(chosen.QtyLeft, context.Language));
        return Advance();
    }

    private async Task<IReadOnlyList<OpenRequestItem>> OpenAsync(FlowContext context, CancellationToken cancellationToken)
    {
        IReadOnlyList<OpenRequestItem> open = await Requests.OpenItemsAsync(context.Draft.ObjectId ?? 0, cancellationToken);
        return [.. open.Take(MaximumOptions)];
    }
}

/// <summary>«✍️ Без документа», step two: how much of it arrived. One number, and no unit to argue about — the
/// unit is the one the request already named.</summary>
internal sealed record DeliveredQuantityStep()
    : UiStep(InvoiceSteps.QuantityStepCode, "materials.invoice.qty.title", InvoiceSteps.ConfirmStepCode)
{
    public override StepInput Accepts => StepInput.Text;

    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Task.FromResult(new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text(
                "materials.invoice.qty",
                context.Draft.Get<string>(InvoiceSteps.ItemKey + "_name") ?? string.Empty,
                context.Draft.Get<string>(InvoiceSteps.ItemKey + "_left") ?? string.Empty,
                context.Draft.Get<string>(InvoiceSteps.ItemKey + "_unit") ?? string.Empty),
            context.Text("materials.invoice.qty.next"))
        {
            Keyboard = new ScreenKeyboard([]),
        });
    }

    public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (!RequestText.TryQuantity(input.Text?.Trim(), out decimal qty) || qty <= 0)
        {
            return Task.FromResult(StepResult.Stay(context.Text("materials.invoice.qty.hint")));
        }

        context.Draft.Set(InvoiceSteps.QuantityKey, qty.ToString(CultureInfo.InvariantCulture));
        return Task.FromResult(Advance());
    }
}
