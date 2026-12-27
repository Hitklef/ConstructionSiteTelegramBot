using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Notifications;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Materials.Infrastructure.Flows;

/// <summary>
/// What this module actually does (plan/15 §4): read what a foreman wrote against the object's resource sheet,
/// create the request with its number, ask the office to decide, tell the foreman what the office decided, and take
/// a request back while nothing has happened to it. The flows and the handler are thin — they resolve the person
/// and call in here, and every check that matters happens on this side of the door.
/// </summary>
public sealed partial class RequestService(
    IRequestStore requests,
    IResourceStore resources,
    IActStore acts,
    IUserDirectory users,
    IObjectDirectory objects,
    ICounters counters,
    Lazy<IApprovals> approvals,
    INotifyUser notify,
    IClock clock,
    IAudit audit,
    IIncidentService incidents,
    ITexts texts,
    RequestCards cards,
    ISettings settings,
    ILogger<RequestService> logger)
{
    /// <summary>
    /// The limit of one request on an object, in kopecks; <c>0</c> is «no limit» (plan/15 §12). An object's override is
    /// its limit; the global value is the limit of every object without one.
    /// </summary>
    public const string LimitSetting = "materials.request_limit_kop";

    /// <summary>The cards, for the steps and the handler that draw lists of their own.</summary>
    public RequestCards Cards => cards;

    /// <summary>What the foreman wrote, read against the object's current sheet — the lines the card draws.</summary>
    public async Task<IReadOnlyList<DraftLine>> ResolveAsync(long objectId, string? written, CancellationToken cancellationToken)
    {
        IReadOnlyList<RequestLine> parsed = RequestText.Parse(written);
        if (parsed.Count == 0)
        {
            return [];
        }

        string[] numbers =
        [
            .. parsed.Where(static line => line.Kind == RequestLineKind.Numbered)
                     .Select(static line => line.PosNo!)
                     .Distinct(StringComparer.Ordinal),
        ];

        IReadOnlyDictionary<string, ResourceItem> positions = await resources.FindAsync(objectId, numbers, cancellationToken);
        IReadOnlyDictionary<long, ResourceBalance> balances = numbers.Length == 0
            ? new Dictionary<long, ResourceBalance>()
            : await resources.BalancesAsync(objectId, cancellationToken);

        return RequestDraft.Resolve(parsed, positions, balances);
    }

    /// <summary>How far back «часто замовляєте» looks (plan/15 §16).</summary>
    public static readonly TimeSpan FrequentWindow = TimeSpan.FromDays(90);

    /// <summary>How many chips the picker offers.</summary>
    public const int FrequentLimit = 4;

    /// <summary>What this person has asked for on the object, per position: what the picker says under a name and offers as a chip.</summary>
    public Task<IReadOnlyList<PositionUse>> PositionUseAsync(long objectId, long userId, CancellationToken cancellationToken) =>
        requests.PositionUseAsync(objectId, userId, clock.UtcNow - FrequentWindow, cancellationToken);

    /// <summary>
    /// What «+» adds in the picker: one of a thing counted in pieces, a tenth of a thing that is measured. The sheet's
    /// unit decides, read the way <see cref="RequestText.Unit"/> reads a foreman's; a unit nobody wrote on the list
    /// is counted in pieces.
    /// </summary>
    public static decimal StepFor(string? unit) =>
        RequestText.Unit(unit) is "т" or "кг" or "м" or "м2" or "м3" or "м²" or "м³" or "л" ? 0.1m : 1m;

    /// <summary>
    /// What the picker page sent back (plan/15 §16), read against the object's current sheet: <paramref name="sheet"/>
    /// is «id:qty;id:qty» over the sheet's positions, <paramref name="off"/> one written line per row for what the
    /// sheet does not have. Every value is a claim: an id that is not a position of the current sheet is dropped, a
    /// quantity that is not a number is a problem on its line, and the lines come back as the card draws them.
    /// </summary>
    public async Task<IReadOnlyList<DraftLine>> ResolvePickAsync(long objectId, string? sheet, string? off, CancellationToken cancellationToken)
    {
        List<DraftLine> lines = [];
        IReadOnlyList<ResourceItem> positions = await resources.PositionsAsync(objectId, cancellationToken);
        Dictionary<long, ResourceItem> byId = positions.ToDictionary(static item => item.Id);
        IReadOnlyDictionary<long, ResourceBalance> balances = positions.Count == 0
            ? new Dictionary<long, ResourceBalance>()
            : await resources.BalancesAsync(objectId, cancellationToken);
        HashSet<long> seen = [];

        foreach (string pair in (sheet ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int colon = pair.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0
                || !long.TryParse(pair.AsSpan(0, colon), NumberStyles.None, CultureInfo.InvariantCulture, out long id)
                || !byId.TryGetValue(id, out ResourceItem? position)
                || !seen.Add(id))
            {
                continue;
            }

            bool numeric = RequestText.TryQuantity(pair[(colon + 1)..], out decimal qty);
            decimal left = balances.TryGetValue(position.Id, out ResourceBalance? balance) ? balance.QtyLeft : position.QtyPlan;
            lines.Add(new DraftLine(
                DraftLineKind.Position,
                position.Id,
                position.PosNo,
                position.Name,
                position.Unit,
                qty,
                left,
                position.PricePlanKop,
                null,
                numeric && qty is > 0 and <= RequestText.MaximumQuantity ? RequestLineProblem.None : RequestLineProblem.Quantity)
            {
                Exhausted = position.IsExhausted,
            });
        }

        foreach (string written in (off ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            (string name, decimal qty, string? unit) = RequestText.ReadWritten(written);
            lines.Add(new DraftLine(
                DraftLineKind.Written,
                null,
                null,
                name.Length > 0 ? name : null,
                unit,
                qty,
                null,
                null,
                written,
                qty > 0 ? RequestLineProblem.None : RequestLineProblem.Quantity));
        }

        return lines;
    }

    /// <summary>The lines of <paramref name="last"/> against the object's sheet as it is now — the card of 🔁 Повторити останню.</summary>
    public async Task<IReadOnlyList<DraftLine>> RepeatAsync(Request last, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(last);

        string[] numbers = [.. last.Items.Select(static item => item.PosNo).OfType<string>().Where(static number => number.Length > 0).Distinct(StringComparer.Ordinal)];
        IReadOnlyDictionary<string, ResourceItem> positions = numbers.Length == 0
            ? new Dictionary<string, ResourceItem>(StringComparer.Ordinal)
            : await resources.FindAsync(last.ObjectId, numbers, cancellationToken);
        IReadOnlyDictionary<long, ResourceBalance> balances = positions.Count == 0
            ? new Dictionary<long, ResourceBalance>()
            : await resources.BalancesAsync(last.ObjectId, cancellationToken);
        return RequestDraft.Repeat(last.Items, positions, balances);
    }

    /// <summary>
    /// What a request comes to at the sheet's plan prices (plan/15 §11 item 2): each line still in the request — not
    /// refused, not taken back — priced by its position, found by id or, after a new version of the sheet, by number.
    /// </summary>
    public async Task<PlanTotal> PlanTotalAsync(Request request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        IReadOnlyList<ResourceItem> sheet = await resources.PositionsAsync(request.ObjectId, cancellationToken);
        Dictionary<long, ResourceItem> byId = sheet.ToDictionary(static position => position.Id);
        Dictionary<string, ResourceItem> byNumber = [];
        foreach (ResourceItem position in sheet)
        {
            byNumber.TryAdd(position.PosNo, position);
        }

        long total = 0;
        int offSheet = 0;
        foreach (RequestItem item in request.Items.Where(static item => item.RejectedAt is null && item.CancelledAt is null))
        {
            ResourceItem? position = item.ResourceItemId is { } id && byId.TryGetValue(id, out ResourceItem? found)
                ? found
                : item.PosNo is { Length: > 0 } number && byNumber.TryGetValue(number, out ResourceItem? numbered) ? numbered : null;
            if (item.OffSheet || position is null)
            {
                offSheet++;
                continue;
            }

            total += (long)Math.Round(position.PricePlanKop * item.QtyOrdered, MidpointRounding.AwayFromZero);
        }

        return new PlanTotal(total, offSheet, Limit(request.ObjectId));
    }

    /// <summary>The object's limit of one request in kopecks, <c>0</c> for none (plan/15 §12).</summary>
    public long Limit(long objectId) => Math.Max(0, settings.Resolve<long>(LimitSetting, userId: null, objectId));

    /// <summary>
    /// ✅ on the card, or the card skipped by the policy gate. The number comes from the object's own counter, so
    /// two foremen pressing ✅ at the same moment get two numbers rather than one number twice; the request, its
    /// lines and their <c>created</c> events are one transaction; and the office is asked only once all of it stands.
    /// </summary>
    public async Task<FlowResult> CreateAsync(
        FlowContext context,
        IReadOnlyList<DraftLine> lines,
        string? rawText,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(lines);

        long objectId = context.Draft.ObjectId ?? throw new InvalidOperationException("The request flow reached the write without an object.");
        ObjectInfo site = objects.FindById(objectId) ?? throw new InvalidOperationException($"Object {objectId} is gone.");

        long sequence = await counters.NextAsync(PublicId.CounterKey(objectId), cancellationToken);
        Request request = await requests.CreateAsync(
            new NewRequest(objectId, context.User.Id, rawText, [.. lines.Select(static line => line.ToItem())]),
            PublicId.Of(site.Code, sequence),
            clock.UtcNow,
            cancellationToken);

        await audit.RecordAsync(Audit("materials.request_created", request, context.User.Id), cancellationToken);
        await incidents.RecordAsync(
            new AppError(
                MaterialsEvents.Created,
                ErrorLevel.Info,
                string.Create(CultureInfo.InvariantCulture, $"request {request.PublicId}: {request.Items.Count} item(s) on object {objectId}")),
            Context(request, context.User.Id),
            cancellationToken);

        // The office decides; part 25 owns the card's delivery, this module owns what it says and what a verdict does.
        Result<Approval> asked = await approvals.Value.RequestAsync(
            new ApprovalRequest(
                ModuleCodes.Materials,
                ApprovalKinds.RequestApproval,
                MaterialsSubjects.Request,
                request.Id,
                context.User.Id,
                RoleCodes.Office,
                objectId),
            cancellationToken);

        if (!asked.IsSuccess)
        {
            LogApprovalRefused(logger, request.PublicId, asked.Error?.Code ?? string.Empty);
        }

        LogCreated(logger, request.PublicId, objectId, request.Items.Count);
        return cards.Created(request, context.Language);
    }

    /// <summary>
    /// The office's verdict, made true in this module's data on Core's own connection and inside its transaction —
    /// so a decision that was announced and not applied cannot happen (plan/25 §4).
    /// </summary>
    public async Task ApplyAsync(ApprovalContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        Request? request = await requests.FindAsync(context.Approval.SubjectId, cancellationToken);
        if (request is null)
        {
            return;
        }

        bool wholeApproval = context.Decision.Items is not { Count: > 0 };
        List<RequestDecision> decisions = wholeApproval
            ?
            [
                .. request.Items
                    .Where(static item => item.Status == RequestStatuses.New)
                    .Select(item => new RequestDecision(
                        item.Id,
                        context.Decision.Verdict == ItemVerdicts.Approve,
                        context.Decision.Comment)),
            ]
            :
            [
                .. context.Decision.Items!.Select(item => new RequestDecision(
                    item.ItemId,
                    item.Verdict == ItemVerdicts.Approve,
                    item.Comment ?? context.Decision.Comment,
                    Ordered: item.Verdict == ItemVerdicts.Approve && item.Changes?.ContainsKey(RequestDecisionFlow.OrderedChange) == true,
                    Expected: ExpectedOf(item))),
            ];

        await requests.DecideAsync(decisions, context.ActorUserId, clock.UtcNow, context.Connection, context.Transaction, cancellationToken);
        bool rejected = context.Decision.Status() == ApprovalStatuses.Rejected;
        await audit.RecordAsync(
            Audit(rejected ? "materials.request_rejected" : "materials.request_approved", request, context.ActorUserId),
            cancellationToken);

        // The foreman hears it from Core, which tells whoever submitted an approval what became of it, naming the
        // request by its card (plan/25 §4). What this module adds is the event of its own catalogue: until
        // 2026-09-28 both were raised by a method nobody called, so the office's decisions never reached the log.
        await incidents.RecordAsync(
            new AppError(
                rejected ? MaterialsEvents.Rejected : MaterialsEvents.Approved,
                ErrorLevel.Info,
                string.Create(CultureInfo.InvariantCulture, $"request {request.PublicId} decided: {context.Decision.Status()}, {decisions.Count} line(s)")),
            Context(request, context.ActorUserId),
            cancellationToken);
    }

    /// <summary>The day an approved line was given in the decision flow (plan/15 §10), when one was.</summary>
    private static DateOnly? ExpectedOf(ItemVerdict item) =>
        item.Changes is { } changes
        && changes.TryGetValue(RequestDecisionFlow.ExpectedChange, out string? value)
        && DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day)
            ? day
            : null;

    /// <summary>
    /// The request an open approval of this module is about, for the decision flow (plan/15 §10); null when the
    /// approval is gone, decided or cancelled meanwhile, or is not a request's.
    /// </summary>
    public async Task<Request?> DecisionSubjectAsync(long approvalId, CancellationToken cancellationToken)
    {
        if (approvalId <= 0
            || await approvals.Value.FindAsync(approvalId, cancellationToken) is not { IsOpen: true } approval
            || approval.Kind != ApprovalKinds.RequestApproval)
        {
            return null;
        }

        return await requests.FindAsync(approval.SubjectId, cancellationToken);
    }

    /// <summary>The approval itself, whatever its state — for saying who decided it when somebody else was first.</summary>
    public Task<Approval?> ApprovalAsync(long approvalId, CancellationToken cancellationToken) =>
        approvals.Value.FindAsync(approvalId, cancellationToken);

    /// <summary>Takes the decision through Core, which checks who may, who was first, and applies it here.</summary>
    public Task<Result<Approval>> DecideAsync(long approvalId, ApprovalDecision decision, long actorUserId, CancellationToken cancellationToken) =>
        approvals.Value.DecideAsync(approvalId, decision, actorUserId, cancellationToken);

    /// <summary>❌ on «Стан заявок»: every line nobody has acted on is taken back, and the office's card is withdrawn.</summary>
    public async Task<string> CancelAsync(long requestId, UserInfo actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);

        Request? request = await OwnAsync(requestId, actor, cancellationToken);
        if (request is null)
        {
            return texts.Resolve("callback.expired", actor.Language);
        }

        int cancelled = await requests.CancelRequestAsync(request.Id, actor.Id, clock.UtcNow, cancellationToken);
        if (cancelled == 0)
        {
            return texts.Resolve("materials.toast.nothing", actor.Language);
        }

        await audit.RecordAsync(Audit("materials.request_cancelled", request, actor.Id), cancellationToken);
        await incidents.RecordAsync(
            new AppError(MaterialsEvents.Cancelled, ErrorLevel.Info, $"request {request.PublicId}: {cancelled} item(s) cancelled by the foreman"),
            Context(request, actor.Id),
            cancellationToken);

        // The office's question goes with the lines it was about: every waiting line has just been taken back, so
        // there is nothing left to decide, and Core turns every copy of the card into «Скасовано автором». Until
        // 2026-09-28 it stayed in the queue as an offer, and ✅ on it approved nothing and told the foreman it had.
        foreach (Approval open in await approvals.Value.OpenForSubjectAsync(ModuleCodes.Materials, MaterialsSubjects.Request, request.Id, cancellationToken))
        {
            await approvals.Value.CancelAsync(open.Id, actor.Id, cancellationToken);
        }

        return texts.Resolve("materials.toast.cancelled", actor.Language);
    }

    /// <summary>The lines «🔒 Закрити заявку» would close: approved, not refused or withdrawn, not delivered in full, not closed.</summary>
    public static IReadOnlyList<RequestItem> Closable(Request request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return
        [
            .. request.Items
                .Where(static item => item.Status is RequestStatuses.Approved or RequestStatuses.Ordered or RequestStatuses.Partial)
                .OrderBy(static item => item.LineNo),
        ];
    }

    /// <summary>The requests of an object that can be closed by hand, oldest first (plan/15 §10).</summary>
    public Task<IReadOnlyList<Request>> ClosableAsync(long objectId, CancellationToken cancellationToken) =>
        requests.ClosableAsync(objectId, CloseListLimit, cancellationToken);

    /// <summary>
    /// «🔒 Закрити заявку» (plan/15 §10): every open line of the request is closed with the reason, the request is
    /// done, and the foreman is told what arrived and why the rest will not. Answers how many lines were closed —
    /// zero when somebody else got there first, or the last of it arrived meanwhile.
    /// </summary>
    public async Task<int> CloseAsync(long requestId, string reason, UserInfo actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);

        if (string.IsNullOrWhiteSpace(reason) || await requests.FindAsync(requestId, cancellationToken) is not { } request)
        {
            return 0;
        }

        IReadOnlyList<RequestItem> closing = Closable(request);
        int closed = await requests.CloseRequestAsync(request.Id, actor.Id, reason.Trim(), clock.UtcNow, cancellationToken);
        if (closed == 0)
        {
            return 0;
        }

        await audit.RecordAsync(Audit("materials.request_closed", request, actor.Id), cancellationToken);
        await incidents.RecordAsync(
            new AppError(
                MaterialsEvents.Closed,
                ErrorLevel.Info,
                string.Create(CultureInfo.InvariantCulture, $"request {request.PublicId}: {closed} line(s) closed by hand")),
            Context(request, actor.Id),
            cancellationToken);

        if (users.FindById(request.CreatedBy) is { } author && author.Id != actor.Id)
        {
            string delivered = string.Join(
                "; ",
                closing.Select(item => texts.Resolve(
                    "materials.close.line",
                    author.Language,
                    item.Name,
                    RequestCards.Amount(item.QtyDelivered, author.Language),
                    RequestCards.Amount(item.QtyOrdered, author.Language),
                    item.Unit)));
            await notify.StatusAsync(
                new NotifySubject(ModuleCodes.Materials, MaterialsSubjects.Request, request.Id, author.Id, request.ObjectId, request.PublicId),
                new StatusEvent(RequestEvents.Closed, ProcessingStates.Done, "materials.notify.closed", [request.PublicId, reason.Trim(), delivered]),
                cancellationToken);
        }

        return closed;
    }

    /// <summary>The requests of an object this person may look at — his own, newest first.</summary>
    public Task<IReadOnlyList<Request>> OfObjectAsync(long objectId, long userId, CancellationToken cancellationToken) =>
        requests.OfObjectAsync(objectId, userId, RequestListLimit, cancellationToken);

    public Task<IReadOnlyList<Request>> OfDayAsync(long userId, DateOnly day, CancellationToken cancellationToken) =>
        requests.OfDayAsync(userId, day, cancellationToken);

    public Task<Request?> FindAsync(long requestId, CancellationToken cancellationToken) =>
        requests.FindAsync(requestId, cancellationToken);

    /// <summary>What this object is still waiting for, oldest order first — what a delivery can arrive against.</summary>
    public Task<IReadOnlyList<OpenRequestItem>> OpenItemsAsync(long objectId, CancellationToken cancellationToken) =>
        requests.OpenItemsAsync(objectId, cancellationToken);

    /// <summary>How many positions the object's current sheet holds; zero when nothing was ever imported.</summary>
    public async Task<int> SheetSizeAsync(long objectId, CancellationToken cancellationToken) =>
        (await resources.CurrentAsync(objectId, cancellationToken))?.Positions ?? 0;

    public Task<IReadOnlyList<ResourceItem>> SheetAsync(long objectId, CancellationToken cancellationToken) =>
        resources.PositionsAsync(objectId, cancellationToken);

    /// <summary>A resource sheet read out of a workbook and stored as a new current version.</summary>
    public async Task<SheetImport> ImportAsync(
        long objectId,
        SheetRead read,
        long? loadedBy,
        long? sourceFileId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(read);

        SheetImport import = await resources.ImportAsync(
            objectId,
            read.Positions,
            loadedBy,
            sourceFileId,
            string.Create(CultureInfo.InvariantCulture, $"header row {read.HeaderRow}, skipped {read.Skipped}, duplicates {read.Duplicates}"),
            read.Skipped,
            read.Duplicates,
            clock.UtcNow,
            cancellationToken);

        await incidents.RecordAsync(
            new AppError(
                MaterialsEvents.SheetImported,
                ErrorLevel.Info,
                string.Create(CultureInfo.InvariantCulture, $"object {objectId}: version {import.Version.VersionNo}, {import.Version.Positions} position(s)")),
            new IncidentContext(ModuleCodes.Materials, "uk", CorrelationScope.Id ?? Guid.Empty, null, null, loadedBy, objectId, "resource_version", import.Version.Id),
            cancellationToken);

        return import;
    }

    /// <summary>An act's resource sheet read out of a workbook and stored as the act that counts (plan/15 §13).</summary>
    public async Task<ActImport> ImportActAsync(
        long objectId,
        string actNo,
        DateOnly actDate,
        SheetRead read,
        long? uploadedBy,
        long? sourceFileId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(read);

        ActImport import = await acts.ImportAsync(objectId, actNo, actDate, read.Positions, uploadedBy, sourceFileId, clock.UtcNow, cancellationToken);

        await incidents.RecordAsync(
            new AppError(
                MaterialsEvents.ActImported,
                ErrorLevel.Info,
                string.Create(CultureInfo.InvariantCulture, $"object {objectId}: act {import.Act.ActNo} of {import.Act.ActDate:yyyy-MM-dd}, {import.Act.Positions} position(s){(import.Replaced ? ", replacing an earlier upload" : string.Empty)}")),
            new IncidentContext(ModuleCodes.Materials, "uk", CorrelationScope.Id ?? Guid.Empty, null, null, uploadedBy, objectId, "act", import.Act.Id),
            cancellationToken);

        return import;
    }

    /// <summary>The current sheet with the positions struck off by hand still on it (plan/15 §14): what the estimator's page draws.</summary>
    public Task<IReadOnlyList<ResourceItem>> WholeSheetAsync(long objectId, CancellationToken cancellationToken) =>
        resources.PositionsAsync(objectId, includeRemoved: true, cancellationToken);

    public Task<ResourceItem?> PositionAsync(long objectId, long itemId, CancellationToken cancellationToken) =>
        resources.FindByIdAsync(objectId, itemId, cancellationToken);

    /// <summary>
    /// The estimator's hand on the sheet (plan/15 §14): one position struck off, marked as run out or put back, or a
    /// new one written under a free number. What was done is one line for the monitoring group — the sheet is the
    /// thing every request is read against, and a change to it by hand is worth a record.
    /// </summary>
    public async Task<SheetEdit> EditSheetAsync(long objectId, long itemId, SheetEditKind kind, UserInfo actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);

        DateTimeOffset now = clock.UtcNow;
        SheetEdit edit = kind switch
        {
            SheetEditKind.Removed => await resources.RemoveAsync(objectId, itemId, actor.Id, now, cancellationToken),
            SheetEditKind.Exhausted => await resources.ExhaustAsync(objectId, itemId, actor.Id, now, cancellationToken),
            SheetEditKind.Restored => await resources.RestoreAsync(objectId, itemId, cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "a position is added with the position itself"),
        };

        if (edit.Item is { } item)
        {
            await SheetEditedAsync(objectId, kind, item, actor, cancellationToken);
        }

        return edit;
    }

    /// <summary>A new position written by hand into the current sheet (plan/15 §14).</summary>
    public async Task<SheetEdit> AddPositionAsync(long objectId, SheetPosition position, UserInfo actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(position);
        ArgumentNullException.ThrowIfNull(actor);

        SheetEdit edit = await resources.AddAsync(objectId, position, actor.Id, clock.UtcNow, cancellationToken);
        if (edit.Item is { } item)
        {
            await SheetEditedAsync(objectId, SheetEditKind.Added, item, actor, cancellationToken);
        }

        return edit;
    }

    private async Task SheetEditedAsync(long objectId, SheetEditKind kind, ResourceItem item, UserInfo actor, CancellationToken cancellationToken)
    {
        string what = kind switch
        {
            SheetEditKind.Removed => "removed",
            SheetEditKind.Exhausted => "exhausted",
            SheetEditKind.Restored => "restored",
            _ => "added",
        };

        await incidents.RecordAsync(
            new AppError(
                MaterialsEvents.SheetEdited,
                ErrorLevel.Info,
                string.Create(CultureInfo.InvariantCulture, $"object {objectId}: position {item.PosNo} «{item.Name}» {what}")),
            new IncidentContext(ModuleCodes.Materials, "uk", CorrelationScope.Id ?? Guid.Empty, null, null, actor.Id, objectId, "resource_item", item.Id),
            cancellationToken);
    }

    /// <summary>
    /// A workbook that could not be read at all. The person was told what to do about it; this is what whoever looks
    /// into a refused export needs — the exception's own words, which the person never has to read.
    /// </summary>
    public void SheetUnreadable(long objectId, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        LogSheetUnreadable(logger, objectId, exception.GetType().Name, exception.Message);
    }

    public string ObjectName(long objectId) => objects.FindById(objectId)?.Name ?? string.Empty;

    public string AuthorName(long userId) => users.FindById(userId)?.FullName ?? string.Empty;

    /// <summary>How many requests one screen of «Стан заявок» shows before the Mini App of part 20 takes over.</summary>
    internal const int RequestListLimit = 10;

    /// <summary>How many requests «🔒 Закрити заявку» offers on one screen, oldest first.</summary>
    public const int CloseListLimit = 20;

    /// <summary>
    /// The request, when it is this person's. A press on somebody else's — a forwarded keyboard, a forged payload —
    /// is a toast for them and a line for the monitoring group (SECURITY §3, part 24).
    /// </summary>
    private async Task<Request?> OwnAsync(long requestId, UserInfo actor, CancellationToken cancellationToken)
    {
        Request? request = await requests.FindAsync(requestId, cancellationToken);
        if (request is null)
        {
            return null;
        }

        if (request.CreatedBy != actor.Id)
        {
            await incidents.RecordAsync(
                new AppError(CoreEvents.CallbackRefused, ErrorLevel.Notice, $"request {request.PublicId} of user {request.CreatedBy} pressed by user {actor.Id}"),
                Context(request, actor.Id),
                cancellationToken);
            return null;
        }

        return request;
    }

    private static IncidentContext Context(Request request, long? actorUserId) =>
        new(
            ModuleCodes.Materials,
            "uk",
            CorrelationScope.Id ?? Guid.Empty,
            null,
            null,
            actorUserId ?? request.CreatedBy,
            request.ObjectId,
            MaterialsSubjects.Request,
            request.Id);

    private static AuditRecord Audit(string action, Request request, long actorUserId) =>
        new(
            action,
            "materials.requests",
            request.Id.ToString(CultureInfo.InvariantCulture),
            actorUserId,
            null,
            ModuleCodes.Materials,
            request.ObjectId,
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["public_id"] = request.PublicId,
                ["items"] = request.Items.Count.ToString(CultureInfo.InvariantCulture),
            },
            CorrelationScope.Id ?? Guid.Empty);

    [LoggerMessage(Level = LogLevel.Information, Message = "Materials request {PublicId}: object {ObjectId}, {Items} item(s)")]
    private static partial void LogCreated(ILogger logger, string publicId, long objectId, int items);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Request {PublicId} was created but the office could not be asked: {Code}")]
    private static partial void LogApprovalRefused(ILogger logger, string publicId, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The resource sheet sent for object {ObjectId} could not be read: {Kind}: {Reason}")]
    private static partial void LogSheetUnreadable(ILogger logger, long objectId, string kind, string reason);
}
