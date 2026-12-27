using System.Globalization;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Flows;

namespace IBK.Bots.Materials.Infrastructure.Operations;

/// <summary>
/// The estimator's hand on the resource sheet (plan/15 §14): the two forms of the Mini App — one position's action,
/// a new position — and what the «📖 Відомість» step does with their answers. The names here are the contract
/// between the pages and the step: a form says which it is and what it carries, and the step reads every value as a
/// claim (SECURITY §5) — the object must be the one the step is on, the position must be on that object's current
/// sheet, the numbers must be numbers.
/// </summary>
public static class SheetForms
{
    /// <summary>The sheet page in its editing dress: rows open their form, and a new position can be added.</summary>
    public const string EditQuery = "edit";

    public const string ObjectQuery = "object";

    public const string ItemQuery = "item";

    /// <summary>One position's form: strike off, mark as run out, put back.</summary>
    public const string PositionRoute = "materials/sheet/position";

    public const string PositionFormId = "mt_sheet_pos";

    /// <summary>A new position's form: number, name, unit, planned quantity, planned price.</summary>
    public const string AddRoute = "materials/sheet/add";

    public const string AddFormId = "mt_sheet_add";

    public const string ObjectField = "object";

    public const string ItemField = "item";

    public const string ActionField = "action";

    public const string RemoveAction = "remove";

    public const string ExhaustAction = "exhaust";

    public const string RestoreAction = "restore";

    public const string PosField = "pos";

    public const string NameField = "name";

    public const string UnitField = "unit";

    public const string QtyField = "qty";

    public const string PriceField = "price";

    /// <summary>The sheet page of one object, open for editing.</summary>
    public static string SheetRoute(long objectId) =>
        MiniAppRoutes.With(MiniApp.MaterialsSheetPage.PageRoute, ObjectQuery, objectId) + "&" + EditQuery + "=1";

    /// <summary>One position's form.</summary>
    public static string PositionFormRoute(long objectId, long itemId) =>
        MiniAppRoutes.With(PositionRoute, ObjectQuery, objectId) + "&" + ItemQuery + "=" + itemId.ToString(CultureInfo.InvariantCulture);

    /// <summary>The new position's form.</summary>
    public static string AddFormRoute(long objectId) => MiniAppRoutes.With(AddRoute, ObjectQuery, objectId);

    /// <summary>
    /// What the step does with a form's answer: the edit, and one line in the person's language saying what became
    /// of it. Every refusal is a sentence too — a form that was answered and then ignored is a form the person fills
    /// in twice.
    /// </summary>
    public static async Task<string> ApplyAsync(FlowContext context, IncomingWebAppData sent, RequestService requests, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(sent);
        ArgumentNullException.ThrowIfNull(requests);

        long objectId = context.Draft.ObjectId ?? 0;
        if (MiniAppFormAnswer.Parse(sent.Data) is not { } answer
            || answer.Form is not (PositionFormId or AddFormId)
            || !long.TryParse(answer.Text(ObjectField), NumberStyles.None, CultureInfo.InvariantCulture, out long claimed)
            || claimed != objectId)
        {
            return context.Text("materials.sheet.form.unreadable");
        }

        return answer.Form == AddFormId
            ? await AddAsync(context, answer, requests, objectId, cancellationToken)
            : await EditAsync(context, answer, requests, objectId, cancellationToken);
    }

    private static async Task<string> EditAsync(FlowContext context, MiniAppFormAnswer answer, RequestService requests, long objectId, CancellationToken cancellationToken)
    {
        if (!long.TryParse(answer.Text(ItemField), NumberStyles.None, CultureInfo.InvariantCulture, out long itemId))
        {
            return context.Text("materials.sheet.form.unreadable");
        }

        SheetEditKind? kind = answer.Text(ActionField) switch
        {
            RemoveAction => SheetEditKind.Removed,
            ExhaustAction => SheetEditKind.Exhausted,
            RestoreAction => SheetEditKind.Restored,
            _ => null,
        };
        if (kind is null)
        {
            return context.Text("materials.sheet.form.unreadable");
        }

        SheetEdit edit = await requests.EditSheetAsync(objectId, itemId, kind.Value, context.User, cancellationToken);
        if (edit.Item is not { } item)
        {
            return Refused(context, edit.Refusal, answer.Text(PosField));
        }

        return kind switch
        {
            SheetEditKind.Removed => context.Text("materials.sheet.removed", item.PosNo, item.Name),
            SheetEditKind.Exhausted => context.Text("materials.sheet.exhausted", item.PosNo, item.Name),
            _ => context.Text("materials.sheet.restored", item.PosNo, item.Name),
        };
    }

    private static async Task<string> AddAsync(FlowContext context, MiniAppFormAnswer answer, RequestService requests, long objectId, CancellationToken cancellationToken)
    {
        string posNo = ResourceSheet.NormalizePosition(answer.Text(PosField));
        string name = answer.Text(NameField) ?? string.Empty;
        string unit = answer.Text(UnitField) ?? string.Empty;
        decimal? qty = ResourceSheet.Number(answer.Text(QtyField));
        long price = ResourceSheet.Kopecks(answer.Text(PriceField));
        if (posNo.Length is 0 or > 32 || name.Length == 0 || unit.Length > 32 || qty is not > 0 || price < 0)
        {
            return context.Text("materials.sheet.add.invalid");
        }

        SheetPosition position = new(
            posNo,
            name.Length > ResourceSheet.MaximumNameLength ? name[..ResourceSheet.MaximumNameLength] : name,
            unit.Length > 0 ? unit : "шт",
            qty.Value,
            price);
        SheetEdit edit = await requests.AddPositionAsync(objectId, position, context.User, cancellationToken);
        return edit.Item is { } item
            ? context.Text("materials.sheet.added", item.PosNo, item.Name, Amount(item.QtyPlan), item.Unit)
            : Refused(context, edit.Refusal, posNo);
    }

    private static string Refused(FlowContext context, SheetEditRefusal? refusal, string? posNo) => refusal switch
    {
        SheetEditRefusal.NumberTaken => context.Text("materials.sheet.number_taken", posNo ?? string.Empty),
        SheetEditRefusal.NoSheet => context.Text("materials.sheet.no_sheet"),
        SheetEditRefusal.Unchanged => context.Text("materials.sheet.unchanged"),
        _ => context.Text("materials.sheet.gone"),
    };

    private static string Amount(decimal value) =>
        value == decimal.Truncate(value)
            ? ((long)value).ToString(CultureInfo.InvariantCulture)
            : value.ToString("0.###", CultureInfo.InvariantCulture);
}
