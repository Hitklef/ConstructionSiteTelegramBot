using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Localization;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Flows;

namespace IBK.Bots.Materials.Infrastructure.MiniApp;

/// <summary>
/// «📦 Що прийшло» (plan/16 §11): the picker of plan/15 §16 in its second dress. Every line of the request with how
/// much of it has arrived so far and a tap for what is still owed; below, the form for what the request did not ask
/// for — name, quantity, unit, the line's money, and which line it came instead of. The answer goes into the «Як
/// передати?» step of the chat, which checks everything again and writes the document. Foreman only, as the
/// delivery is his to report; «📦 Без заявки» opens the same page with no request lines on it.
/// </summary>
internal sealed class DeliveryPickerPage(IRequestStore requests, IObjectDirectory objects, ITexts texts) : IMiniAppPageProvider
{
    public const string PageRoute = "materials/delivery/new";

    public const string FormId = "mt_delivery_pick";

    /// <summary>«itemId:qty;…» — the request's lines and what arrived of each.</summary>
    public const string LinesField = "sheet";

    /// <summary>One line per row — «name qty unit», a tab, the money in kopecks, a tab, the «замість» item id.</summary>
    public const string OffField = "off";

    public const string ObjectQuery = "object";

    /// <summary>The request, or <see cref="Unrequested"/> for a lorry nobody asked for.</summary>
    public const string RequestQuery = "request";

    public const string Unrequested = "none";

    public string Route => PageRoute;

    public string ModuleCode => ModuleCodes.Materials;

    public string TitleKey => "materials.app.deliver.title";

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Foreman];

    public bool OnHome => false;

    /// <summary>The page of one request, or of none (<paramref name="requestId"/> null — «📦 Без заявки»).</summary>
    public static string RouteFor(long objectId, long? requestId) =>
        MiniAppRoutes.With(PageRoute, ObjectQuery, objectId) + "&" + RequestQuery + "=" + (requestId?.ToString(CultureInfo.InvariantCulture) ?? Unrequested);

    public async Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string language = context.Language;
        string title = texts.Resolve(TitleKey, language);
        ObjectInfo? site = context.Query.Number(ObjectQuery) is { } asked && context.Person.CanUseObject(asked) ? objects.FindById(asked) : null;
        if (site is null)
        {
            return Gone(title, "materials.app.pick.no_object", language);
        }

        // The request is this person's, of this object, and still open for a delivery — or the page is about none.
        Request? request = null;
        if (context.Query.Text(RequestQuery) != Unrequested)
        {
            request = context.Query.Number(RequestQuery) is { } requestId
                ? await requests.FindAsync(requestId, cancellationToken).ConfigureAwait(false)
                : null;
            if (request is null || request.CreatedBy != context.Person.Id || request.ObjectId != site.Id || !RequestStatuses.IsOpenForDelivery(request.Status))
            {
                return Gone(title, "materials.app.deliver.request_gone", language);
            }
        }

        List<MiniAppPickerItem> items = [];
        if (request is not null)
        {
            foreach (RequestItem item in request.Items.Where(static item => item.Status is not (RequestStatuses.Rejected or RequestStatuses.Cancelled)))
            {
                items.Add(new MiniAppPickerItem(
                    item.Id.ToString(CultureInfo.InvariantCulture),
                    item.PosNo is { Length: > 0 } pos ? pos : item.LineNo.ToString(CultureInfo.InvariantCulture),
                    item.Name,
                    item.Unit,
                    RequestService.StepFor(item.Unit))
                {
                    Ordered = item.QtyOrdered,
                    Delivered = item.QtyDelivered,
                });
            }
        }

        string T(string key) => texts.Resolve("materials.app.deliver." + key, language);
        string P(string key) => texts.Resolve("materials.app.pick." + key, language);
        MiniAppPickerTexts words = new(
            T("search"), P("all"), P("no"), P("name"), P("found"), P("frequent"), P("ordered"), P("exhausted"),
            T("request_group"), T("off_group"), T("off_link"), P("off_placeholder"), T("off_hint"), P("off_add"),
            T("nothing"), P("none_chosen"), T("chosen"), T("next"), P("too_many"), P("bad_qty"), P("too_long"),
            P("off_name"), P("off_qty"), P("off_unit"), P("off_bad_name"), P("off_whole"))
        {
            Received = T("received"),
            Left = T("left"),
            Complete = T("complete"),
            Money = T("money"),
            BadMoney = T("bad_money"),
            Instead = T("instead"),
            InsteadNone = T("instead_none"),
        };

        return new MiniAppPage(title)
        {
            Lead = request is null
                ? texts.Resolve("materials.app.deliver.lead.unrequested", language, site.Name)
                : texts.Resolve("materials.app.deliver.lead", language, request.PublicId, Formats.Day(DateOnly.FromDateTime(Formats.Local(request.CreatedAt).DateTime)), site.Name),
            Picker = new MiniAppPicker(FormId, items, words)
            {
                MaximumLines = RequestDraft.MaximumLines,
                Units = RequestText.PickerUnits,
                TakesMoney = true,
                TakesInstead = request is not null,
            },
            Notes = [texts.Resolve(request is null ? "materials.app.deliver.note.review" : "materials.app.deliver.note", language)],
        };
    }

    private MiniAppPage Gone(string title, string key, string language) =>
        new(title)
        {
            Empty = texts.Resolve(key, language),
            Links = [MiniAppLink.Close(texts.Resolve("app.back.chat", language))],
        };
}
