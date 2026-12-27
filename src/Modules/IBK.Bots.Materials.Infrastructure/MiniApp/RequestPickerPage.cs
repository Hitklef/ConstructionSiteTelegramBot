using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Flows;

namespace IBK.Bots.Materials.Infrastructure.MiniApp;

/// <summary>
/// «Нова заявка» on the phone (plan/15 §16, owner 2026-10-22): every position of the object's current sheet — number
/// and name, with what this foreman has already asked for under it and the estimator's «закінчився» — each with a
/// counter, a search over the list, the positions they pick most often as chips, and a box for what the sheet does
/// not have. The page writes nothing: its «Далі» answers into the «🧾 Позиції» step of the chat, which reads the
/// answer as a claim and draws the card the foreman then confirms. Opened again from the card's «✏️ Виправити», it
/// shows what was picked — the counters and the written lines come from the chat's draft.
/// </summary>
internal sealed class RequestPickerPage(RequestService requests, IResourceStore resources, IObjectDirectory objects, IDraftAdministration drafts, ITexts texts) : IMiniAppPageProvider
{
    public const string PageRoute = "materials/request/new";

    /// <summary>What the answer says it is; the step checks it first.</summary>
    public const string FormId = "mt_request_pick";

    public const string SheetField = "sheet";

    public const string OffField = "off";

    public const string ObjectQuery = "object";

    public string Route => PageRoute;

    public string ModuleCode => ModuleCodes.Materials;

    public string TitleKey => "materials.app.pick.title";

    /// <summary>
    /// A foreman's page and nobody else's (owner, 2026-10-22): a request is the foreman's to make — the estimator has
    /// no «➕ Нова заявка» in the chat, and has no reason to see this list either. The shell answers a person without
    /// the role the way it answers a page that does not exist.
    /// </summary>
    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Foreman];

    public bool OnHome => false;

    /// <summary>The page of one object, open for editing — what the step's keyboard button opens.</summary>
    public static string RouteFor(long objectId) => MiniAppRoutes.With(PageRoute, ObjectQuery, objectId);

    public async Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string language = context.Language;
        string title = texts.Resolve(TitleKey, language);
        ObjectInfo? site = context.Query.Number(ObjectQuery) is { } asked && context.Person.CanUseObject(asked) ? objects.FindById(asked) : null;
        if (site is null)
        {
            return new MiniAppPage(title)
            {
                Empty = texts.Resolve("materials.app.pick.no_object", language),
                Links = [MiniAppLink.Close(texts.Resolve("app.back.chat", language))],
            };
        }

        ResourceVersion? version = await resources.CurrentAsync(site.Id, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<ResourceItem> positions = version is null ? [] : await resources.PositionsAsync(site.Id, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<PositionUse> uses = await requests.PositionUseAsync(site.Id, context.Person.Id, cancellationToken).ConfigureAwait(false);
        Dictionary<string, PositionUse> byNumber = uses.ToDictionary(static use => use.PosNo, StringComparer.Ordinal);
        IReadOnlyList<DraftLine> picked = await PickedAsync(context, site.Id, cancellationToken).ConfigureAwait(false);
        Dictionary<long, decimal> quantities = picked
            .Where(static line => line.Kind == DraftLineKind.Position && line.ResourceItemId is not null)
            .GroupBy(static line => line.ResourceItemId!.Value)
            .ToDictionary(static group => group.Key, static group => group.First().Qty);

        List<MiniAppPickerItem> items = new(positions.Count);
        foreach (ResourceItem position in positions)
        {
            PositionUse? use = byNumber.GetValueOrDefault(position.PosNo);
            items.Add(new MiniAppPickerItem(
                position.Id.ToString(CultureInfo.InvariantCulture),
                position.PosNo,
                position.Name,
                position.Unit,
                RequestService.StepFor(position.Unit))
            {
                Ordered = use?.Ordered ?? 0,
                Exhausted = position.IsExhausted,
                Quantity = quantities.GetValueOrDefault(position.Id),
            });
        }

        IReadOnlyList<MiniAppPickerLine> written =
        [
            .. picked.Where(static line => line.Kind == DraftLineKind.Written && line.Qty > 0)
                     .Select(static line => new MiniAppPickerLine(line.Name ?? line.RawText ?? string.Empty, line.Qty, line.Unit ?? string.Empty)),
        ];

        // The chips: the positions this person named most often lately, most often first, ties by the sheet's order.
        Dictionary<string, int> order = positions.Select(static (position, index) => (position.PosNo, index)).ToDictionary(static pair => pair.PosNo, static pair => pair.index, StringComparer.Ordinal);
        IReadOnlyList<string> frequent =
        [
            .. uses.Where(use => use.Recent > 0 && order.ContainsKey(use.PosNo))
                   .OrderByDescending(static use => use.Recent)
                   .ThenBy(use => order[use.PosNo])
                   .Take(RequestService.FrequentLimit)
                   .Select(use => positions[order[use.PosNo]].Id.ToString(CultureInfo.InvariantCulture)),
        ];

        string T(string key) => texts.Resolve("materials.app.pick." + key, language);
        MiniAppPickerTexts words = new(
            T("search"), T("all"), T("no"), T("name"), T("found"), T("frequent"), T("ordered"), T("exhausted"),
            T("sheet_group"), T("off_group"), T("off_link"), T("off_placeholder"), T("off_hint"), T("off_add"),
            T("nothing"), T("none_chosen"), T("chosen"), T("next"), T("too_many"), T("bad_qty"), T("too_long"),
            T("off_name"), T("off_qty"), T("off_unit"), T("off_bad_name"), T("off_whole"));

        return new MiniAppPage(title)
        {
            Lead = version is null
                ? texts.Resolve("materials.app.pick.lead.no_sheet", language, site.Name)
                : texts.Resolve("materials.app.pick.lead", language, site.Name, version.VersionNo),
            Picker = new MiniAppPicker(FormId, items, words)
            {
                Frequent = frequent,
                OffLines = written,
                MaximumLines = RequestDraft.MaximumLines,
                Units = RequestText.PickerUnits,
            },
            Notes = [texts.Resolve("materials.app.pick.note", language)],
        };
    }

    /// <summary>
    /// What the chat's draft already holds for this object — the lines of a card the person is coming back to fix —
    /// or nothing: a draft of another flow, another object, or none at all starts the page empty.
    /// </summary>
    private async Task<IReadOnlyList<DraftLine>> PickedAsync(MiniAppContext context, long objectId, CancellationToken cancellationToken)
    {
        if (context.Bot.Length == 0 || context.Person.TelegramUserId is not { } chatId)
        {
            return [];
        }

        DraftSnapshot? draft = await drafts.FindAsync(context.Bot, chatId, cancellationToken).ConfigureAwait(false);
        return draft is { ModuleCode: ModuleCodes.Materials } && draft.FlowCode == RequestFlow.FlowCode && draft.Draft.ObjectId == objectId
            ? DraftLines.Read(draft.Draft)
            : [];
    }
}
