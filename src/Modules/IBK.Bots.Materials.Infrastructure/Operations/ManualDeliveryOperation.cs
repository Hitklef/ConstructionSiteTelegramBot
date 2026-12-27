using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Ui;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Deliveries;
using IBK.Bots.Materials.Infrastructure.Flows;

namespace IBK.Bots.Materials.Infrastructure.Operations;

/// <summary>
/// The office entering a delivery itself (plan/17 §4). The paper is on a desk, the foreman never photographed it,
/// and the material is on site — so somebody types it in. This is the one path in the module that posts without
/// anybody being asked, and that is right: the office is who would have been asked.
/// </summary>
internal sealed class ManualDeliveryOperation(DeliveryService deliveries, IUserModuleState state) : IModuleOperation
{
    public const string OperationCode = "materials.manual_delivery";

    public string Code => OperationCode;

    public string ModuleCode => ModuleCodes.Materials;

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Admin];

    public string CaptionKey => "materials.op.manual_delivery";

    public IFlow Flow { get; } = new ManualDeliveryFlow(deliveries, state);
}

/// <summary>Object → the line it answers → how much → for how much → who brought it and on what paper → when.</summary>
internal sealed class ManualDeliveryFlow(DeliveryService deliveries, IUserModuleState state) : IFlow
{
    public const string FlowCode = "materials.manual_delivery";

    public const string ObjectStepCode = "object";

    public const string ItemStepCode = "item";

    public const string QuantityStepCode = "qty";

    public const string PriceStepCode = "price";

    public const string DocumentStepCode = "doc";

    /// <summary>«Коли привезли?» (plan/15 §11 item 4, «Дата поставки»).</summary>
    public const string DateStepCode = "date";

    public const string ItemKey = "manual_item";

    /// <summary>Who brought it, as typed; empty when skipped.</summary>
    public const string SupplierKey = "manual_supplier";

    /// <summary>The paper's number, as typed; empty when skipped.</summary>
    public const string DocNoKey = "manual_doc_no";

    public const string QuantityKey = "manual_qty";

    public const string PriceKey = "manual_price";

    public string Code => FlowCode;

    public string ModuleCode => ModuleCodes.Materials;

    public string MenuKey => "materials.op.manual_delivery";

    public IReadOnlyList<IStep> Steps { get; } =
    [
        new ObjectStep(ObjectStepCode, ModuleCodes.Materials, ItemStepCode, state),
        new ManualItemStep(deliveries),
        new ManualQuantityStep(),
        new ManualPriceStep(deliveries),
        new ManualDocumentStep(),
        new ManualDateStep(deliveries),
    ];
}

/// <summary>What arrived: the open lines of this object, one button each.</summary>
internal sealed record ManualItemStep(DeliveryService Deliveries)
    : UiStep(ManualDeliveryFlow.ItemStepCode, "materials.manual.item.title", ManualDeliveryFlow.QuantityStepCode)
{
    /// <summary>More than this is a list nobody reads; the rest arrive as a photographed document.</summary>
    public const int MaximumOptions = 12;

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        IReadOnlyList<OpenRequestItem> open = await OpenAsync(context, cancellationToken);
        return new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text(open.Count == 0 ? "materials.manual.item.empty" : "materials.manual.item"),
            context.Text("materials.manual.item.next"))
        {
            Keyboard = ScreenKeyboard.Column(
            [
                .. open.Select(item => ScreenOption.Literal(
                    item.Id.ToString(CultureInfo.InvariantCulture),
                    context.Text("materials.invoice.item.one", item.Name, RequestCards.Amount(item.QtyLeft, context.Language), item.Unit))),
            ]),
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
            return StepResult.Stay(context.Text("materials.manual.item.hint"));
        }

        context.Draft.Set(ManualDeliveryFlow.ItemKey, action);
        context.Draft.Set(ManualDeliveryFlow.ItemKey + "_name", chosen.Name);
        context.Draft.Set(ManualDeliveryFlow.ItemKey + "_unit", chosen.Unit);
        context.Draft.Set(ManualDeliveryFlow.ItemKey + "_left", RequestCards.Amount(chosen.QtyLeft, context.Language));
        return Advance();
    }

    private async Task<IReadOnlyList<OpenRequestItem>> OpenAsync(FlowContext context, CancellationToken cancellationToken) =>
        [.. (await Deliveries.OpenItemsAsync(context.Draft.ObjectId ?? 0, cancellationToken)).Take(MaximumOptions)];
}

/// <summary>How much of it.</summary>
internal sealed record ManualQuantityStep()
    : UiStep(ManualDeliveryFlow.QuantityStepCode, "materials.manual.qty.title", ManualDeliveryFlow.PriceStepCode)
{
    public override StepInput Accepts => StepInput.Text;

    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Task.FromResult(new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text(
                "materials.manual.qty",
                context.Draft.Get<string>(ManualDeliveryFlow.ItemKey + "_name") ?? string.Empty,
                context.Draft.Get<string>(ManualDeliveryFlow.ItemKey + "_left") ?? string.Empty,
                context.Draft.Get<string>(ManualDeliveryFlow.ItemKey + "_unit") ?? string.Empty),
            context.Text("materials.manual.qty.next"))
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
            return Task.FromResult(StepResult.Stay(context.Text("materials.manual.qty.hint")));
        }

        context.Draft.Set(ManualDeliveryFlow.QuantityKey, qty.ToString(CultureInfo.InvariantCulture));
        return Task.FromResult(Advance());
    }
}

/// <summary>
/// The unit price, in the money a person writes: «152,50». Whether it may be skipped is the admin's decision
/// (<c>office.allow_post_without_price</c>, plan/05 §4) — a delivery with no price is a number that will have to
/// be found again later, so the default is that it may not.
/// </summary>
internal sealed record ManualPriceStep(DeliveryService Deliveries)
    : UiStep(ManualDeliveryFlow.PriceStepCode, "materials.manual.price.title", ManualDeliveryFlow.DocumentStepCode)
{
    private const string SkipAction = "skip";

    public override StepInput Accepts => StepInput.Text;

    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        // «або пропустіть» only where there is a ⏭ to press: until 2026-09-28 the screen offered to skip a price that
        // the setting made compulsory, and the button it spoke of was not there.
        return Task.FromResult(new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text(
                "materials.manual.price",
                context.Draft.Get<string>(ManualDeliveryFlow.ItemKey + "_unit") ?? string.Empty),
            context.Text(Deliveries.AllowsPostWithoutPrice ? "materials.manual.price.next" : "materials.manual.price.next_required"))
        {
            Keyboard = Deliveries.AllowsPostWithoutPrice
                ? ScreenKeyboard.Column([context.Option(SkipAction, "materials.manual.price.skip")])
                : new ScreenKeyboard([]),
        });
    }

    public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (input.Button == SkipAction)
        {
            return Task.FromResult(Deliveries.AllowsPostWithoutPrice
                ? Advance()
                : StepResult.Stay(context.Text("materials.manual.price.required")));
        }

        long kopecks = ResourceSheet.Kopecks(input.Text);
        if (kopecks <= 0)
        {
            return Task.FromResult(StepResult.Stay(context.Text("materials.manual.price.hint")));
        }

        context.Draft.Set(ManualDeliveryFlow.PriceKey, kopecks.ToString(CultureInfo.InvariantCulture));
        return Task.FromResult(Advance());
    }
}

/// <summary>Who brought it and on what paper — optional, because the point of this path is that the paper is late.</summary>
internal sealed record ManualDocumentStep()
    : UiStep(ManualDeliveryFlow.DocumentStepCode, "materials.manual.doc.title", ManualDeliveryFlow.DateStepCode)
{
    private const string SkipAction = "skip";

    public override StepInput Accepts => StepInput.Text;

    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Task.FromResult(new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text("materials.manual.doc"),
            context.Text("materials.manual.doc.next"))
        {
            Keyboard = ScreenKeyboard.Column([context.Option(SkipAction, "materials.manual.doc.skip")]),
        });
    }

    public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        (string? supplier, string? docNo) = input.Button == SkipAction ? (null, null) : Read(input.Text);
        if (supplier?.Length > MaximumSupplierLength || docNo?.Length > MaximumDocNoLength)
        {
            // Refused where it is typed: the columns are 200 and 64 characters, and until 2026-10-02 a long sentence
            // failed the write after the document had been created, burning a D-number.
            return Task.FromResult(StepResult.Stay(context.Text(
                "materials.manual.doc.long",
                MaximumSupplierLength.ToString(CultureInfo.InvariantCulture),
                MaximumDocNoLength.ToString(CultureInfo.InvariantCulture))));
        }

        context.Draft.Set(ManualDeliveryFlow.SupplierKey, supplier ?? string.Empty);
        context.Draft.Set(ManualDeliveryFlow.DocNoKey, docNo ?? string.Empty);
        return Task.FromResult(Advance());
    }

    private const int MaximumSupplierLength = DeliveryLimits.SupplierLength;

    private const int MaximumDocNoLength = DeliveryLimits.DocNoLength;

    /// <summary>«Будпостач, РН-4512» — the supplier, then the document, because that is how it is said out loud.</summary>
    private static (string? Supplier, string? DocNo) Read(string? text)
    {
        if (text is not { Length: > 0 } written)
        {
            return (null, null);
        }

        string[] parts = written.Split(',', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return parts.Length switch
        {
            0 => (null, null),
            1 => (parts[0], null),
            _ => (parts[0], parts[1]),
        };
    }
}

/// <summary>
/// When it arrived (plan/15 §11 item 4): «Сьогодні (dd.MM)», «Вчора (dd.MM)» or a typed <c>дд.мм</c> — the most
/// recent such day; a day still ahead is refused, because a delivery that has not come is not entered by hand. The
/// day is the document's date (<c>deliveries.doc_date</c>); until 2026-10-07 it was always today.
/// </summary>
internal sealed record ManualDateStep(DeliveryService Deliveries)
    : UiStep(ManualDeliveryFlow.DateStepCode, "materials.manual.date.title", null)
{
    private const string TodayAction = "today";

    private const string YesterdayAction = "yesterday";

    public override StepInput Accepts => StepInput.Text;

    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        DateOnly today = Formats.Today(context.Clock);
        return Task.FromResult(new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text("materials.manual.date"),
            context.Text("materials.manual.date.next"))
        {
            Keyboard = ScreenKeyboard.Pairs(
            [
                context.Option(TodayAction, "materials.manual.date.today", Formats.Day(today)),
                context.Option(YesterdayAction, "materials.manual.date.yesterday", Formats.Day(today.AddDays(-1))),
            ]),
        });
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        DateOnly today = Formats.Today(context.Clock);
        DateOnly day;
        if (input.IsButton(TodayAction))
        {
            day = today;
        }
        else if (input.IsButton(YesterdayAction))
        {
            day = today.AddDays(-1);
        }
        else if (!Formats.TryParseDay(input.Text, today, out day))
        {
            return StepResult.Stay(context.Text("materials.manual.date.hint", Formats.Day(today)));
        }

        // «05.01.2027» typed with the year: still a day that has not come.
        if (day > today)
        {
            return StepResult.Stay(context.Text("materials.manual.date.future", Formats.Day(today)));
        }

        if (!long.TryParse(context.Draft.Get<string>(ManualDeliveryFlow.ItemKey), NumberStyles.None, CultureInfo.InvariantCulture, out long itemId)
            || !decimal.TryParse(context.Draft.Get<string>(ManualDeliveryFlow.QuantityKey), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal qty))
        {
            return StepResult.Stay(context.Text("materials.manual.item.hint"));
        }

        long? price = long.TryParse(context.Draft.Get<string>(ManualDeliveryFlow.PriceKey), NumberStyles.None, CultureInfo.InvariantCulture, out long kopecks)
            ? kopecks
            : null;

        Delivery posted = await Deliveries.PostManualAsync(
            context,
            itemId,
            qty,
            price,
            context.Draft.Get<string>(ManualDeliveryFlow.SupplierKey) is { Length: > 0 } supplier ? supplier : null,
            context.Draft.Get<string>(ManualDeliveryFlow.DocNoKey) is { Length: > 0 } docNo ? docNo : null,
            day,
            cancellationToken);
        return StepResult.Finish(new FlowResult(
            ProcessingStates.Done,
            context.Text("materials.manual.done", posted.PublicId, context.Draft.Get<string>(ManualDeliveryFlow.ItemKey + "_name") ?? string.Empty),
            context.Text("materials.manual.done.next"))
        {
            SubjectType = MaterialsSubjects.Delivery,
            SubjectId = posted.Id,
        });
    }
}
