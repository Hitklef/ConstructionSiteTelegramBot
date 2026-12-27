using System.Globalization;
using System.Text.Json;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Files;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Notifications;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Modules;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Flows;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Materials.Infrastructure.Deliveries;

/// <summary>
/// What happens to a delivery note (plan/16 §4, §10). The rule that shapes every method here is the one in §4's own
/// words: **nothing is posted by the foreman's ✅**. He sends the photographs; the estimator checks what was read,
/// answers its questions (✏️) and decides; and only that decision moves a delivered quantity (since 2026-10-07 the
/// foreman no longer checks the reading himself). Everything else — the numbering, the reading, the matching, the
/// substitution memory — exists to make those two conversations short.
/// </summary>
public sealed partial class DeliveryService(
    IDeliveryStore deliveries,
    IRequestStore requests,
    IResourceStore resources,
    IMatchingMemory memory,
    IInvoiceRecognition recognition,
    InvoiceMatcher matcher,
    IFiles files,
    ITelegramTransports transports,
    IJobs jobs,
    IUserDirectory users,
    IObjectDirectory objects,
    ICounters counters,
    Lazy<IApprovals> approvals,
    INotifyUser notify,
    ISettings settings,
    IClock clock,
    IAudit audit,
    IIncidentService incidents,
    ITexts texts,
    DeliveryCards cards,
    INotifications outbox,
    MainMenuComposer menu,
    IBotInstanceCatalog instances,
    ScreenRenderer renderer,
    ILogger<DeliveryService> logger)
{
    /// <summary>plan/05 §4: a document with nothing to argue about is posted without waiting for the office.</summary>
    public const string AutoPostSetting = "office.auto_post";

    /// <summary>plan/05 §4: whether the office may post a line whose price nobody knows.</summary>
    public const string PriceSetting = "office.allow_post_without_price";

    /// <summary>plan/05 §4 (pending owner decision): whether a delivery with no request at all is accepted.</summary>
    public const string UnrequestedSetting = "materials.allow_unrequested";

    /// <summary>The counter every delivery's <c>D-00012</c> comes from (DB_SCHEMA §4).</summary>
    public const string CounterKey = "materials.deliveries";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public DeliveryCards Cards => cards;

    /// <summary>The same, for one person on one site: the key is scoped in the catalogue, so an override for an object or a person counts (2026-10-02).</summary>
    public bool AllowsUnrequestedFor(long userId, long? objectId) => settings.Resolve<bool>(UnrequestedSetting, userId, objectId);

    /// <summary>
    /// A foreman sent a photograph of a delivery note (plan/16 §4): the row, its pages, the job that reads them and
    /// the acknowledgement — and nothing else on his thread. The pages are fetched here rather than in the job, so
    /// that a full disk, a photo Telegram will not hand over, or a document somebody already sent is said while the
    /// person is still looking at the screen they sent it from, instead of arriving as a failed card seconds later.
    /// </summary>
    public async Task<Delivery> SubmitAsync(
        FlowContext context,
        long? requestId,
        string source,
        IReadOnlyList<IncomingPhoto> photos,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(photos);

        long objectId = context.Draft.ObjectId ?? throw new InvalidOperationException("The invoice flow reached the write without an object.");
        Guid correlationId = CorrelationScope.Id ?? CorrelationScope.New();
        long sequence = await counters.NextAsync(CounterKey, cancellationToken);
        Delivery delivery = await deliveries.CreateAsync(
            new NewDelivery(objectId, requestId, source, context.User.Id, requestId is null, photos.Count > 0 ? photos[0].FileUniqueId : null),
            "D-" + sequence.ToString("00000", CultureInfo.InvariantCulture),
            clock.UtcNow,
            cancellationToken);

        int page = 0;
        foreach (IncomingPhoto photo in photos)
        {
            page++;
            if (await PageAsync(context, delivery, photo, page, correlationId, cancellationToken) is { } fileId)
            {
                await deliveries.AttachFileAsync(delivery.Id, fileId, page, cancellationToken);
            }
        }

        await jobs.EnqueueAsync(
            new NewJob(MaterialsJobs.RecognizeInvoice, Payload(delivery.Id), null, ModuleCodes.Materials, DedupeKey(delivery.Id), correlationId),
            cancellationToken);

        int? acknowledged = await notify.AcknowledgeAsync(
            new NotifySubject(ModuleCodes.Materials, MaterialsSubjects.Delivery, delivery.Id, context.User.Id, objectId, delivery.PublicId),
            context.Bot,
            context.ChatId,
            "materials.ack.invoice",
            null,
            cancellationToken);

        if (acknowledged is { } card)
        {
            await deliveries.SetCardMessageAsync(delivery.Id, card, cancellationToken);
            delivery = delivery with { CardMessageId = card };
        }

        await audit.RecordAsync(Audit("materials.delivery_submitted", delivery, context.User.Id), cancellationToken);
        LogSubmitted(logger, delivery.PublicId, objectId, photos.Count);
        return delivery;
    }

    /// <summary>One page of the document, from Telegram into the platform's buffer (plan/12 §4).</summary>
    private async Task<long?> PageAsync(
        FlowContext context,
        Delivery delivery,
        IncomingPhoto photo,
        int pageNo,
        Guid correlationId,
        CancellationToken cancellationToken)
    {
        ITelegramTransport? transport = transports.Find(context.Bot);
        if (transport is null)
        {
            throw new InvalidOperationException($"Bot {context.Bot} has no transport in this process.");
        }

        // A directory of its own per page: Telegram names a downloaded file after its id, and two documents being
        // fetched at the same moment must never be able to meet over one name.
        string inbox = Path.Combine(Path.GetTempPath(), "ibk-materials-inbox", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(inbox);
        DownloadedFile? downloaded = await transport.DownloadAsync(photo.FileId, inbox, cancellationToken);
        if (downloaded is null)
        {
            Directory.Delete(inbox, recursive: true);
            LogPageLost(logger, delivery.PublicId, pageNo);
            return null;
        }

        try
        {
            Result<FileRegistration> registered = await files.RegisterAsync(
                new NewFile(
                    ModuleCodes.Materials,
                    FileKinds.Photo,
                    "image/jpeg",
                    delivery.PublicId,
                    pageNo,
                    Formats.Today(clock),
                    delivery.ObjectId,
                    MaterialsSubjects.Delivery,
                    delivery.Id,
                    context.User.Id,
                    photo.FileId,
                    photo.FileUniqueId,
                    correlationId),
                downloaded.Path,
                cancellationToken);

            if (!registered.IsSuccess)
            {
                LogPageRefused(logger, delivery.PublicId, pageNo, registered.Error!.Code);
                return null;
            }

            return registered.Value.File.Id;
        }
        finally
        {
            if (Directory.Exists(inbox))
            {
                Directory.Delete(inbox, recursive: true);
            }
        }
    }

    /// <summary>Whether this bot may take a photograph in at all, and whether it has seen this one before.</summary>
    public Result CheckStorage() => files.CheckStorage();

    /// <summary>
    /// The delivery a photograph is already a page of, wherever in it: the first page is on the delivery's own row, the
    /// others only in the platform's file registry (plan/16 §10).
    /// </summary>
    public async Task<Delivery?> PageOwnerAsync(string fileUniqueId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(fileUniqueId))
        {
            return null;
        }

        if (await deliveries.FindByFileAsync(fileUniqueId, cancellationToken) is { } first)
        {
            return first;
        }

        return await files.FindByTelegramUniqueIdAsync(fileUniqueId, cancellationToken) is { SubjectType: MaterialsSubjects.Delivery, SubjectId: { } id }
            ? await deliveries.FindAsync(id, cancellationToken)
            : null;
    }

    public static string Payload(long deliveryId) => JsonSerializer.Serialize(new JobPayload(deliveryId), Json);

    public static long? ReadPayload(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<JobPayload>(payload, Json)?.Id;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string DedupeKey(long deliveryId) =>
        string.Create(CultureInfo.InvariantCulture, $"materials:delivery:{deliveryId}:recognize");

    /// <summary>
    /// The job's work: read the pages, match what they say against what was ordered, and put the document in front of
    /// the estimator. A photograph that is no document is the foreman's to send again, with an explanation; a model
    /// that is merely unavailable is left alone for the scheduler to try again, and one that stays so hands the
    /// estimator the photographs to type in.
    /// </summary>
    public async Task<Delivery?> ProcessAsync(long deliveryId, CancellationToken cancellationToken) =>
        await ProcessAsync(deliveryId, attempt: 1, cancellationToken);

    /// <inheritdoc cref="ProcessAsync(long, CancellationToken)"/>
    /// <param name="deliveryId">The document.</param>
    /// <param name="attempt">Which attempt of the job this is: the last one closes a document the model could not be reached for.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public async Task<Delivery?> ProcessAsync(long deliveryId, int attempt, CancellationToken cancellationToken)
    {
        Delivery? delivery = await deliveries.FindAsync(deliveryId, cancellationToken);
        if (delivery is null || delivery.Status != DeliveryStatuses.Recognizing)
        {
            return delivery;
        }

        UserInfo? author = users.FindById(delivery.ReportedBy);
        string language = author?.Language ?? Languages.Default;
        IReadOnlyList<long> pages = await deliveries.FilesAsync(delivery.Id, cancellationToken);

        RecognizedDelivery read = await recognition.ReadAsync(delivery.Id, pages, cancellationToken);
        if (read.Outcome == RecognitionOutcome.Unavailable)
        {
            if (attempt < JobRetries.MaximumAttempts && !AiErrors.IsFinal(read.ErrorCode))
            {
                // Nothing is wrong with the document; the scheduler will try again.
                throw new InvalidOperationException($"Delivery {delivery.PublicId}: the model is unavailable; retrying later.");
            }

            // The attempts are spent, or no retry would help (AI off, the budget gone). The photographs are here and
            // the material is on site, so the document goes to the estimator with its photos and no lines, to be
            // entered by hand (plan/16 §4, §10 — until 2026-10-07 it was closed as unreadable and the foreman was
            // asked to start again; before 2026-10-02 it stayed «recognizing» with nobody asked).
            await incidents.RecordAsync(
                new AppError(MaterialsEvents.DeliveryUnreadable, ErrorLevel.Notice, $"delivery {delivery.PublicId}: recognition unavailable after {attempt} attempt(s) — {read.Notes}; sent to the office to enter by hand"),
                Context(delivery, delivery.ReportedBy),
                cancellationToken);
            await HandOverAsync(delivery, DeliveryStatuses.Recognizing, delivery.ReportedBy, language, autoPost: false, cancellationToken);
            return await deliveries.FindAsync(delivery.Id, cancellationToken);
        }

        if (read.Outcome == RecognitionOutcome.Unreadable)
        {
            await deliveries.SetStatusAsync(delivery.Id, DeliveryStatuses.Recognizing, DeliveryStatuses.Unreadable, cancellationToken: cancellationToken);
            await incidents.RecordAsync(
                new AppError(MaterialsEvents.DeliveryUnreadable, ErrorLevel.Notice, $"delivery {delivery.PublicId}: {read.Notes}"),
                Context(delivery, delivery.ReportedBy),
                cancellationToken);
            await ResultAsync(delivery, cards.Unreadable(delivery, language), cancellationToken);
            return await deliveries.FindAsync(delivery.Id, cancellationToken);
        }

        delivery = await deliveries.ReadAsync(delivery.Id, read.Header, read.Lines, read.Documents, cancellationToken);
        MatchSummary summary = await matcher.MatchAsync(delivery, language, cancellationToken);

        delivery = (await deliveries.FindAsync(delivery.Id, cancellationToken))!;
        await incidents.RecordAsync(
            new AppError(
                MaterialsEvents.DeliveryRead,
                ErrorLevel.Info,
                string.Create(CultureInfo.InvariantCulture, $"delivery {delivery.PublicId}: {summary.Matched} matched, {summary.Questions} question(s)")),
            Context(delivery, delivery.ReportedBy),
            cancellationToken);

        // The foreman checked his request when he sent it; what the paper says is the estimator's to confirm
        // (plan/16 §10, 2026-10-07). Until then the foreman was asked «✅ Так, все вірно» first.
        await HandOverAsync(delivery, DeliveryStatuses.Recognizing, delivery.ReportedBy, language, autoPost: true, cancellationToken);
        return await deliveries.FindAsync(delivery.Id, cancellationToken);
    }

    /// <summary>
    /// The document goes to the estimator — or, with <c>office.auto_post</c> on and nothing on it to argue about, is
    /// posted and the estimator only told (plan/16 §4). The foreman's acknowledgement is drawn over with where it is
    /// now, so his phone gets no new message until the result (plan/16 §10).
    /// </summary>
    private async Task HandOverAsync(Delivery delivery, string from, long actorUserId, string language, bool autoPost, CancellationToken cancellationToken)
    {
        if (!await deliveries.SetStatusAsync(delivery.Id, from, DeliveryStatuses.AwaitingOffice, actorUserId, cancellationToken: cancellationToken))
        {
            return;
        }

        if (autoPost && settings.Resolve<bool>(AutoPostSetting, actorUserId, delivery.ObjectId) && delivery.IsClean)
        {
            await PostAsync(delivery.Id, actorUserId, comment: null, cancellationToken);
            Delivery posted = (await deliveries.FindAsync(delivery.Id, cancellationToken))!;
            await ResultAsync(posted, await PostedCardAsync(posted, language, cancellationToken), cancellationToken);
            return;
        }

        Result<Approval> asked = await approvals.Value.RequestAsync(
            new ApprovalRequest(
                ModuleCodes.Materials,
                delivery.IsUnrequested ? ApprovalKinds.UnrequestedDelivery : Kind(delivery),
                MaterialsSubjects.Delivery,
                delivery.Id,
                actorUserId,
                RoleCodes.Office,
                delivery.ObjectId),
            cancellationToken);

        if (asked.IsSuccess)
        {
            await deliveries.SetStatusAsync(
                delivery.Id,
                DeliveryStatuses.AwaitingOffice,
                DeliveryStatuses.AwaitingOffice,
                approvalId: asked.Value.Id,
                cancellationToken: cancellationToken);
        }
        else
        {
            LogApprovalRefused(logger, delivery.PublicId, asked.Error?.Code ?? string.Empty);
        }

        await ResultAsync(delivery, cards.Sent(delivery, language), cancellationToken);
    }

    /// <summary>
    /// The office's decision, made true in this module's data. An approval posts the document; a rejection closes it
    /// with the reason; a per-line correction (✏️, plan/17 §10) rebinds, re-quantifies and re-prices what the estimator
    /// said, adds the lines the model missed, strikes off what is not to be counted, and posts the rest. A verdict is
    /// the decider's claim and is checked here: a line of another document, or a request line of another object, is
    /// not this decision's to touch (SECURITY §5).
    /// </summary>
    public async Task ApplyReviewAsync(ApprovalContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        Delivery? delivery = await deliveries.FindAsync(context.Approval.SubjectId, cancellationToken);
        if (delivery is null)
        {
            return;
        }

        Dictionary<long, DeliveryLine> lines = delivery.Lines.ToDictionary(static line => line.Id);
        foreach (ItemVerdict verdict in context.Decision.Items ?? [])
        {
            DeliveryLine? line = verdict.ItemId > 0 ? lines.GetValueOrDefault(verdict.ItemId) : null;
            if (verdict.ItemId > 0 && line is null)
            {
                continue;
            }

            if (verdict.Verdict == ItemVerdicts.Reject)
            {
                if (line is not null)
                {
                    await deliveries.AmendLineAsync(line.Id, null, null, null, DeliveryLineStatuses.Rejected, null, verdict.Comment, cancellationToken);
                }

                continue;
            }

            // «Change» carries what the line should be instead, in the module's own shape (DeliveryChanges).
            if (verdict.Changes is not { Count: > 0 } changes
                || await RevisionAsync(delivery, line, changes, verdict.Comment, cancellationToken) is not { } change)
            {
                continue;
            }

            if (line is null)
            {
                await deliveries.AddLineAsync(delivery.Id, change.Added!, change.Revision, cancellationToken);
                continue;
            }

            await deliveries.ReviseLineAsync(line.Id, change.Revision, cancellationToken);
            if (change.Revision.RequestItemId is { } bound && line.NeedsAnswer)
            {
                await memory.ResolveAsync(line.Id, bound.ToString(CultureInfo.InvariantCulture), context.ActorUserId, clock.UtcNow, cancellationToken);
            }
        }

        if (context.Decision.Status() == ApprovalStatuses.Rejected)
        {
            await deliveries.SetStatusAsync(
                delivery.Id,
                DeliveryStatuses.AwaitingOffice,
                DeliveryStatuses.Rejected,
                context.ActorUserId,
                context.Decision.Comment,
                cancellationToken: cancellationToken);
            await audit.RecordAsync(Audit("materials.delivery_rejected", delivery, context.ActorUserId), cancellationToken);
            await incidents.RecordAsync(
                new AppError(MaterialsEvents.DeliveryRefused, ErrorLevel.Info, $"delivery {delivery.PublicId} refused by the office: {context.Decision.Comment}"),
                Context(delivery, context.ActorUserId),
                cancellationToken);
            return;
        }

        // What the bot learns from the decision is written before the lines are posted, and the posting is the last
        // write that cannot be taken back: Core's approval transaction commits after this method returns, so a
        // failure in the learning (its own connections) would otherwise have rolled the decision back with the lines
        // already posted and the foreman already told (2026-10-02). What remains after the posting — the audit row
        // — is one INSERT.
        await LearnAsync(delivery, context.ActorUserId, cancellationToken);
        await PostAsync(delivery.Id, context.ActorUserId, context.Decision.Comment, cancellationToken);
        await audit.RecordAsync(Audit("materials.delivery_posted", delivery, context.ActorUserId), cancellationToken);
    }

    /// <summary>
    /// What one «change» verdict says, as a revision of a line — or, for a line the estimator typed in (an id of zero or
    /// less), the line itself. Nothing when it says nothing this module can use: no request line of this object, no
    /// quantity for a new line.
    /// </summary>
    private async Task<(LineRevision Revision, NewDeliveryLine? Added)?> RevisionAsync(
        Delivery delivery,
        DeliveryLine? line,
        IReadOnlyDictionary<string, string> changes,
        string? note,
        CancellationToken cancellationToken)
    {
        long? bound = changes.TryGetValue(DeliveryChanges.RequestItem, out string? requested)
            && long.TryParse(requested, NumberStyles.None, CultureInfo.InvariantCulture, out long requestItemId)
            && requestItemId > 0
                ? requestItemId
                : null;
        decimal? qty = changes.TryGetValue(DeliveryChanges.Qty, out string? amount)
            && decimal.TryParse(amount, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal parsed)
            && parsed > 0
                ? parsed
                : null;
        long? price = changes.TryGetValue(DeliveryChanges.Price, out string? kopecks)
            && long.TryParse(kopecks, NumberStyles.None, CultureInfo.InvariantCulture, out long unitPrice)
                ? unitPrice
                : null;
        bool? substitution = changes.TryGetValue(DeliveryChanges.Substitution, out string? analogue)
            ? analogue is not ("0" or "false")
            : bound is null ? null : false;

        // A quantity changed on a line that stays where it is still moves what it owes; the line it is bound to says how much.
        bound ??= qty is not null ? line?.RequestItemId : null;
        RequestItem? item = bound is { } id ? await ItemOfObjectAsync(id, delivery.ObjectId, cancellationToken) : null;
        if (bound is not null && item is null)
        {
            return null;
        }

        decimal delivered = qty ?? line?.Qty ?? 0;
        (decimal Surplus, decimal Shortage)? owed = item is null ? null : InvoiceMatch.Compare(delivered, Math.Max(0, item.QtyOrdered - item.QtyDelivered));

        if (line is null)
        {
            if (item is null || qty is null || !changes.TryGetValue(DeliveryChanges.Name, out string? name) || string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            string unit = changes.TryGetValue(DeliveryChanges.Unit, out string? written) && !string.IsNullOrWhiteSpace(written) ? written.Trim() : item.Unit;
            long? sum = price is { } each ? Money.Sum(each, qty.Value) : null;
            return (
                new LineRevision(item.Id, item.ResourceItemId, qty, price, sum, substitution ?? false, owed?.Surplus, owed?.Shortage, note),
                new NewDeliveryLine(name.Trim(), unit, qty.Value, price, sum));
        }

        if (item is null && qty is null && price is null && substitution is null)
        {
            return null;
        }

        long? total = (qty is not null || price is not null) && (price ?? line.PriceKop) is { } known ? Money.Sum(known, delivered) : null;
        return (new LineRevision(item?.Id, item?.ResourceItemId, qty, price, total, substitution, owed?.Surplus, owed?.Shortage, note), null);
    }

    /// <summary>A request line, when it belongs to this object; <see langword="null"/> for anything else.</summary>
    private async Task<RequestItem?> ItemOfObjectAsync(long requestItemId, long objectId, CancellationToken cancellationToken) =>
        await requests.FindByItemAsync(requestItemId, cancellationToken) is { } request && request.ObjectId == objectId
            ? request.Items.FirstOrDefault(item => item.Id == requestItemId)
            : null;

    /// <summary>
    /// The document an open delivery approval is about, while it is still the estimator's to decide — what the
    /// correction flow (✏️) works on. <see langword="null"/> once somebody decided it or it moved on.
    /// </summary>
    public async Task<Delivery?> CorrectionSubjectAsync(long approvalId, CancellationToken cancellationToken)
    {
        if (approvalId <= 0
            || await approvals.Value.FindAsync(approvalId, cancellationToken) is not { IsOpen: true } approval
            || approval.ModuleCode != ModuleCodes.Materials
            || approval.SubjectType != MaterialsSubjects.Delivery)
        {
            return null;
        }

        return await deliveries.FindAsync(approval.SubjectId, cancellationToken) is { Status: DeliveryStatuses.AwaitingOffice } delivery
            ? delivery
            : null;
    }

    /// <summary>The approval itself, whatever its state — for saying who decided it when somebody else was first.</summary>
    public Task<Approval?> ApprovalAsync(long approvalId, CancellationToken cancellationToken) =>
        approvals.Value.FindAsync(approvalId, cancellationToken);

    /// <summary>Takes the decision through Core, which checks who may, who was first, and applies it here.</summary>
    public Task<Result<Approval>> DecideAsync(long approvalId, ApprovalDecision decision, long actorUserId, CancellationToken cancellationToken) =>
        approvals.Value.DecideAsync(approvalId, decision, actorUserId, cancellationToken);

    /// <summary>
    /// What a line of this document may be counted against (plan/17 §10, the form's choice): every request line of the
    /// object still waiting for material, oldest first, and whatever the document's lines are bound to already.
    /// </summary>
    public async Task<IReadOnlyList<DeliveryLineOption>> LineOptionsAsync(Delivery delivery, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);

        Dictionary<long, string> numbers = [];
        List<DeliveryLineOption> options = [];
        foreach (OpenRequestItem open in await requests.OpenItemsAsync(delivery.ObjectId, cancellationToken))
        {
            if (!numbers.TryGetValue(open.RequestId, out string? number))
            {
                number = (await requests.FindAsync(open.RequestId, cancellationToken))?.PublicId ?? string.Empty;
                numbers[open.RequestId] = number;
            }

            options.Add(new DeliveryLineOption(open.Id, number, open.Name, open.Unit, open.QtyLeft));
        }

        foreach (long bound in delivery.Lines.Select(static line => line.RequestItemId).OfType<long>().Distinct())
        {
            if (options.Exists(option => option.RequestItemId == bound)
                || await requests.FindByItemAsync(bound, cancellationToken) is not { } request
                || request.Items.FirstOrDefault(item => item.Id == bound) is not { } item)
            {
                continue;
            }

            options.Add(new DeliveryLineOption(item.Id, request.PublicId, item.Name, item.Unit, Math.Max(0, item.QtyOrdered - item.QtyDelivered)));
        }

        return options;
    }

    /// <summary>
    /// Posts the document and tells the foreman what it did to his requests — with the estimator's own words when the
    /// decision carried some (the correction form's comment).
    /// </summary>
    public async Task<int> PostAsync(long deliveryId, long actorUserId, string? comment, CancellationToken cancellationToken)
    {
        int posted = await deliveries.PostAsync(deliveryId, actorUserId, clock.UtcNow, cancellationToken);
        if (posted == 0)
        {
            return 0;
        }

        Delivery delivery = (await deliveries.FindAsync(deliveryId, cancellationToken))!;
        await incidents.RecordAsync(
            new AppError(MaterialsEvents.DeliveryPosted, ErrorLevel.Info, $"delivery {delivery.PublicId}: {posted} line(s) posted"),
            Context(delivery, actorUserId),
            cancellationToken);

        // The people to tell are the ones waiting for the material: the authors of the requests the lines were counted
        // against — not whoever handed the document in. The matcher binds a line to the oldest open line of the
        // object (FIFO, plan/16 §4), so a note attached to one request may have moved another's quantity, another
        // foreman's even; each of them hears about his own request (until 2026-10-02 only the attached request's
        // author was told, and about the attached request only).
        IReadOnlyList<(Request Request, HashSet<long> Touched)> counted = await CountedAgainstAsync(delivery, cancellationToken);
        if (counted.Count == 0)
        {
            if (users.FindById(delivery.ReportedBy) is { } reporter)
            {
                await TellPostedAsync(delivery, reporter, RequestEvents.Delivered, texts.Resolve("materials.delivery.posted.next", reporter.Language), comment, cancellationToken);
            }
        }
        else
        {
            foreach ((Request request, HashSet<long> touched) in counted)
            {
                if (users.FindById(request.CreatedBy) is { } author)
                {
                    await TellPostedAsync(
                        delivery,
                        author,
                        string.Create(CultureInfo.InvariantCulture, $"{RequestEvents.Delivered}:{request.Id}"),
                        DeliveredSummary(request, touched, author.Language),
                        comment,
                        cancellationToken);
                }
            }
        }

        LogPosted(logger, delivery.PublicId, posted);
        return posted;
    }

    private Task TellPostedAsync(Delivery delivery, UserInfo person, string eventCode, string summary, string? comment, CancellationToken cancellationToken)
    {
        (string key, string name) = Posted(delivery, "materials.notify.posted");
        return notify.StatusAsync(
            new NotifySubject(ModuleCodes.Materials, MaterialsSubjects.Delivery, delivery.Id, person.Id, delivery.ObjectId, delivery.PublicId),
            new StatusEvent(eventCode, ProcessingStates.Done, key, [name, summary], comment is { Length: > 0 } ? comment : null),
            cancellationToken);
    }

    /// <summary>
    /// What a posting is called (plan/15 §11 item 5, plan/16 §10): «Накладну РН-4512», «Накладні РН-4512, РН-4519» when
    /// the submission held several papers, and «Поставку D-00002» when there was no paper at all — until 2026-10-07 a
    /// delivery reported in words was announced as «Накладну D-00002».
    /// </summary>
    private static (string Key, string Name) Posted(Delivery delivery, string key)
    {
        IReadOnlyList<string> numbers = delivery.DocumentNumbers;
        return numbers.Count switch
        {
            0 => (key + ".nodoc", delivery.PublicId),
            1 => (key, numbers[0]),
            _ => (key + ".many", string.Join(", ", numbers)),
        };
    }

    /// <summary>Every request the posted lines were counted against, each with the ids of its lines that were touched.</summary>
    private async Task<IReadOnlyList<(Request Request, HashSet<long> Touched)>> CountedAgainstAsync(Delivery delivery, CancellationToken cancellationToken)
    {
        Dictionary<long, (Request Request, HashSet<long> Touched)> byRequest = [];
        foreach (long requestItemId in delivery.Lines
            .Where(static line => line.Status == DeliveryLineStatuses.Posted && line.RequestItemId is not null)
            .Select(static line => line.RequestItemId!.Value))
        {
            if (byRequest.Values.Any(entry => entry.Request.Items.Any(item => item.Id == requestItemId)))
            {
                byRequest.Values.First(entry => entry.Request.Items.Any(item => item.Id == requestItemId)).Touched.Add(requestItemId);
                continue;
            }

            if (await requests.FindByItemAsync(requestItemId, cancellationToken) is { } request)
            {
                byRequest[request.Id] = (request, [requestItemId]);
            }
        }

        return [.. byRequest.Values.OrderBy(static entry => entry.Request.Id)];
    }

    /// <summary>What the estimator confirmed — a wording, an analogue — becomes something this bot remembers.</summary>
    public async Task LearnAsync(Delivery delivery, long officeUserId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);

        Delivery current = (await deliveries.FindAsync(delivery.Id, cancellationToken)) ?? delivery;
        IReadOnlyDictionary<long, string> ordered = await OrderedNamesAsync(current, cancellationToken);
        string supplier = NameMatch.Normalize(current.Supplier);

        // The lines about to be posted — pending and bound to a request line — or, when called after the posting, the
        // ones that were.
        foreach (DeliveryLine line in current.Lines.Where(static line => line.RequestItemId is not null && line.Status is DeliveryLineStatuses.Posted or DeliveryLineStatuses.Pending))
        {
            if (line.RequestItemId is not { } requestItemId || !ordered.TryGetValue(requestItemId, out string? orderedName))
            {
                continue;
            }

            string document = NameMatch.Normalize(line.NameInDoc);
            string target = NameMatch.Normalize(orderedName);
            if (string.Equals(document, target, StringComparison.Ordinal))
            {
                continue;
            }

            if (line.IsSubstitution)
            {
                await memory.RecordSubstitutionAsync(
                    current.ObjectId,
                    supplier.Length > 0 ? supplier : null,
                    line.ResourceItemId,
                    target,
                    document,
                    current.ReportedBy,
                    officeUserId,
                    clock.UtcNow,
                    cancellationToken);
            }

            // Whatever the wording was, this bot now knows what it means here. A line the office bound by hand has
            // no position of its own — that is exactly the line worth remembering — so the position is taken from
            // the request line it was bound to.
            long? resourceItemId = line.ResourceItemId
                ?? (await requests.FindByItemAsync(requestItemId, cancellationToken))
                    ?.Items.FirstOrDefault(item => item.Id == requestItemId)?.ResourceItemId;

            if (resourceItemId is { } known
                && await resources.PositionsAsync(current.ObjectId, cancellationToken) is { } sheet
                && sheet.FirstOrDefault(item => item.Id == known) is { } position)
            {
                await memory.RememberAsync(
                    document,
                    supplier.Length > 0 ? supplier : null,
                    current.ObjectId,
                    position.PosNo,
                    position.Name,
                    line.IsSubstitution ? DictionarySources.Substitution : DictionarySources.OfficeAnswer,
                    cancellationToken);
            }
        }
    }

    /// <summary>The foreman said what arrived without a document (plan/16 §4 «✍️ Без документа»).</summary>
    public async Task<Delivery> SubmitWordsAsync(
        FlowContext context,
        long requestItemId,
        decimal qty,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        Request? request = await requests.FindByItemAsync(requestItemId, cancellationToken);
        RequestItem? item = request?.Items.FirstOrDefault(line => line.Id == requestItemId);
        if (request is null || item is null)
        {
            throw new InvalidOperationException($"Request item {requestItemId} is gone.");
        }

        long sequence = await counters.NextAsync(CounterKey, cancellationToken);
        Delivery delivery = await deliveries.CreateAsync(
            new NewDelivery(request.ObjectId, request.Id, DeliverySources.Words, context.User.Id),
            "D-" + sequence.ToString("00000", CultureInfo.InvariantCulture),
            clock.UtcNow,
            cancellationToken);

        delivery = await deliveries.ReadAsync(
            delivery.Id,
            new DeliveryHeader(null, Formats.Today(clock), null, null, null),
            [new NewDeliveryLine(item.Name, item.Unit, qty, null, null)],
            cancellationToken);

        // It is bound to the line the foreman pointed at; nobody has to guess, so nobody is asked.
        DeliveryLine line = delivery.Lines[0];
        (decimal surplus, decimal shortage) = InvoiceMatch.Compare(qty, item.QtyOrdered - item.QtyDelivered);
        await deliveries.ApplyMatchesAsync(
            [
                new LineMatch(
                    line.Id,
                    new MatchCandidate("req:" + item.Id.ToString(CultureInfo.InvariantCulture), item.PosNo, item.ResourceItemId, item.Id, item.Name, item.Unit, 1),
                    item.Id,
                    MatchKinds.Manual,
                    1,
                    surplus,
                    shortage,
                    texts.Resolve("materials.match.words", context.Language)),
            ],
            cancellationToken);

        await deliveries.SetStatusAsync(delivery.Id, DeliveryStatuses.Recognizing, DeliveryStatuses.AwaitingOffice, context.User.Id, cancellationToken: cancellationToken);
        Result<Approval> asked = await approvals.Value.RequestAsync(
            new ApprovalRequest(
                ModuleCodes.Materials,
                ApprovalKinds.DeliveryByWords,
                MaterialsSubjects.Delivery,
                delivery.Id,
                context.User.Id,
                RoleCodes.Office,
                request.ObjectId),
            cancellationToken);
        if (!asked.IsSuccess)
        {
            LogApprovalRefused(logger, delivery.PublicId, asked.Error?.Code ?? string.Empty);
        }

        await audit.RecordAsync(Audit("materials.delivery_by_words", delivery, context.User.Id), cancellationToken);
        return (await deliveries.FindAsync(delivery.Id, cancellationToken))!;
    }

    /// <summary>
    /// The office entering a delivery itself (plan/17 §4, operation <c>materials.manual_delivery</c>): the paper is
    /// on somebody's desk, the foreman never sent it, and the material is on site. There is no approval here and
    /// there should not be — the office is the approver, and asking it to approve its own typing would be a form
    /// with an extra page. It is posted at once, and the foreman is told, which is the part that matters to him.
    /// </summary>
    public async Task<Delivery> PostManualAsync(
        FlowContext context,
        long requestItemId,
        decimal qty,
        long? priceKop,
        string? supplier,
        string? docNo,
        DateOnly docDate,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        Request? request = await requests.FindByItemAsync(requestItemId, cancellationToken);
        RequestItem? item = request?.Items.FirstOrDefault(line => line.Id == requestItemId);
        if (request is null || item is null)
        {
            throw new InvalidOperationException($"Request item {requestItemId} is gone.");
        }

        long sequence = await counters.NextAsync(CounterKey, cancellationToken);
        Delivery delivery = await deliveries.CreateAsync(
            new NewDelivery(request.ObjectId, request.Id, DeliverySources.Office, context.User.Id),
            "D-" + sequence.ToString("00000", CultureInfo.InvariantCulture),
            clock.UtcNow,
            cancellationToken);

        delivery = await deliveries.ReadAsync(
            delivery.Id,
            new DeliveryHeader(docNo, docDate, supplier, priceKop is { } price ? Money.Sum(price, qty) : null, null),
            [new NewDeliveryLine(item.Name, item.Unit, qty, priceKop, priceKop is { } unit ? Money.Sum(unit, qty) : null)],
            cancellationToken);

        DeliveryLine line = delivery.Lines[0];
        (decimal surplus, decimal shortage) = InvoiceMatch.Compare(qty, item.QtyOrdered - item.QtyDelivered);
        await deliveries.ApplyMatchesAsync(
            [
                new LineMatch(
                    line.Id,
                    new MatchCandidate("req:" + item.Id.ToString(CultureInfo.InvariantCulture), item.PosNo, item.ResourceItemId, item.Id, item.Name, item.Unit, 1),
                    item.Id,
                    MatchKinds.Manual,
                    1,
                    surplus,
                    shortage,
                    texts.Resolve("materials.match.office", context.Language)),
            ],
            cancellationToken);

        await deliveries.SetStatusAsync(delivery.Id, DeliveryStatuses.Recognizing, DeliveryStatuses.AwaitingOffice, context.User.Id, cancellationToken: cancellationToken);
        await PostAsync(delivery.Id, context.User.Id, comment: null, cancellationToken);
        await audit.RecordAsync(Audit("materials.delivery_manual", delivery, context.User.Id), cancellationToken);
        return (await deliveries.FindAsync(delivery.Id, cancellationToken))!;
    }

    /// <summary>
    /// The foreman filled the form of plan/16 §11: the request's lines with what arrived of each, and what else
    /// came. Everything the page sent is a claim and is checked here: the request is this person's and open, every
    /// line named is the request's, every quantity a number above zero. The request lines are priced at the plan
    /// price of their sheet position and bound by hand; a line declared a replacement is bound to the line it
    /// replaces as a substitution; the rest goes through the matcher as a read paper does. Then the rule of the
    /// rails: against a request, nothing added, every line priced, nothing over what is owed — posted at once and
    /// the office told; anything else — the estimator's, with every line filled in.
    /// </summary>
    public async Task<DeliveryFormOutcome> SubmitFormAsync(
        FlowContext context,
        long? requestId,
        IReadOnlyList<DeliveryFormPick> picks,
        IReadOnlyList<DeliveryFormLine> extra,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(picks);
        ArgumentNullException.ThrowIfNull(extra);

        string language = context.Language;
        long objectId = context.Draft.ObjectId ?? 0;

        Request? request = null;
        if (requestId is { } wanted)
        {
            request = await requests.FindAsync(wanted, cancellationToken);
            if (request is null
                || request.CreatedBy != context.User.Id
                || request.ObjectId != objectId
                || !RequestStatuses.IsOpenForDelivery(request.Status))
            {
                return DeliveryFormOutcome.Refused(texts.Resolve("materials.form.request_gone", language));
            }
        }
        else if (!AllowsUnrequestedFor(context.User.Id, objectId) || picks.Count > 0)
        {
            return DeliveryFormOutcome.Refused(texts.Resolve("materials.form.request_gone", language));
        }

        // The request's lines, by id — refused and withdrawn ones are nobody's to deliver against.
        Dictionary<long, RequestItem> items = request is null
            ? []
            : request.Items
                .Where(static item => item.Status is not (RequestStatuses.Rejected or RequestStatuses.Cancelled))
                .ToDictionary(static item => item.Id);
        List<(RequestItem Item, decimal Qty)> chosen = [];
        foreach (DeliveryFormPick pick in picks)
        {
            // A line the request does not have, or one named twice: the page is not where that is explained.
            if (!items.TryGetValue(pick.RequestItemId, out RequestItem? item) || chosen.Any(entry => entry.Item.Id == pick.RequestItemId))
            {
                return DeliveryFormOutcome.Refused(texts.Resolve("materials.form.line_gone", language));
            }

            if (pick.Qty <= 0 || pick.Qty > RequestText.MaximumQuantity)
            {
                return DeliveryFormOutcome.Refused(texts.Resolve("materials.form.bad_qty", language, item.Name));
            }

            chosen.Add((item, pick.Qty));
        }

        foreach (DeliveryFormLine line in extra)
        {
            if (line.Name.Trim().Length is < 2 or > ResourceSheet.MaximumNameLength || line.Qty <= 0 || line.Qty > RequestText.MaximumQuantity)
            {
                return DeliveryFormOutcome.Refused(texts.Resolve("materials.form.bad_line", language, line.Name.Trim()));
            }

            if (line.InsteadOfItemId is { } instead && !items.ContainsKey(instead))
            {
                return DeliveryFormOutcome.Refused(texts.Resolve("materials.form.line_gone", language));
            }
        }

        if (chosen.Count + extra.Count == 0)
        {
            return DeliveryFormOutcome.Refused(texts.Resolve("materials.form.empty", language));
        }

        if (chosen.Count + extra.Count > RequestDraft.MaximumLines)
        {
            return DeliveryFormOutcome.Refused(texts.Resolve("materials.form.too_many", language, RequestDraft.MaximumLines.ToString(CultureInfo.InvariantCulture)));
        }

        // The plan price of every request line that has a sheet position; a line off the sheet has none.
        Dictionary<long, long> planPrices = [];
        foreach ((RequestItem item, decimal _) in chosen)
        {
            if (item.ResourceItemId is { } resourceItemId
                && await resources.FindByIdAsync(objectId, resourceItemId, cancellationToken) is { PricePlanKop: > 0 } position)
            {
                planPrices[item.Id] = position.PricePlanKop;
            }
        }

        List<NewDeliveryLine> lines = [];
        foreach ((RequestItem item, decimal qty) in chosen)
        {
            long? price = planPrices.TryGetValue(item.Id, out long plan) ? plan : null;
            lines.Add(new NewDeliveryLine(item.Name, item.Unit, qty, price, price is { } unit ? Money.Sum(unit, qty) : null, 0, price is null ? null : PriceSources.Plan));
        }

        foreach (DeliveryFormLine line in extra)
        {
            long? price = line.SumKop is { } sum and > 0 ? (long)Math.Round(sum / line.Qty, MidpointRounding.AwayFromZero) : null;
            lines.Add(new NewDeliveryLine(line.Name.Trim(), line.Unit, line.Qty, price, price is null ? null : line.SumKop, 0, price is null ? null : PriceSources.Foreman));
        }

        long sequence = await counters.NextAsync(CounterKey, cancellationToken);
        Delivery delivery = await deliveries.CreateAsync(
            new NewDelivery(objectId, request?.Id, DeliverySources.Form, context.User.Id, IsUnrequested: request is null),
            "D-" + sequence.ToString("00000", CultureInfo.InvariantCulture),
            clock.UtcNow,
            cancellationToken);
        delivery = await deliveries.ReadAsync(delivery.Id, new DeliveryHeader(null, Formats.Today(clock), null, null, null), lines, cancellationToken);

        // The lines the foreman named are bound by hand — nobody has to guess, so nobody is asked (as «✍️ Без
        // документа» did); a replacement is bound to what it replaces, as a substitution. What the same submission
        // already claimed on a request line counts against the next line bound to it.
        Dictionary<long, decimal> claimed = [];
        List<LineMatch> decided = [];
        bool surplus = false;
        for (int index = 0; index < chosen.Count; index++)
        {
            (RequestItem item, decimal qty) = chosen[index];
            decided.Add(Bind(delivery.Lines[index], item, qty, MatchKinds.Manual, texts.Resolve("materials.match.form", language), claimed, ref surplus));
        }

        for (int index = 0; index < extra.Count; index++)
        {
            if (extra[index].InsteadOfItemId is { } instead)
            {
                decided.Add(Bind(delivery.Lines[chosen.Count + index], items[instead], extra[index].Qty, MatchKinds.Substitution, texts.Resolve("materials.match.form_instead", language, items[instead].Name), claimed, ref surplus));
            }
        }

        await deliveries.ApplyMatchesAsync(decided, cancellationToken);
        if (extra.Any(static line => line.InsteadOfItemId is null))
        {
            delivery = (await deliveries.FindAsync(delivery.Id, cancellationToken))!;
            await matcher.MatchAsync(delivery, language, cancellationToken);
        }

        delivery = (await deliveries.FindAsync(delivery.Id, cancellationToken))!;
        await audit.RecordAsync(Audit("materials.delivery_by_form", delivery, context.User.Id), cancellationToken);

        bool rails = request is not null
            && extra.Count == 0
            && !surplus
            && delivery.Lines.All(static line => line.PriceKop is not null);
        if (!rails)
        {
            await HandOverAsync(delivery, DeliveryStatuses.Recognizing, context.User.Id, language, autoPost: false, cancellationToken);
            return DeliveryFormOutcome.Handed(delivery);
        }

        await deliveries.SetStatusAsync(delivery.Id, DeliveryStatuses.Recognizing, DeliveryStatuses.AwaitingOffice, context.User.Id, cancellationToken: cancellationToken);
        await PostAsync(delivery.Id, context.User.Id, texts.Resolve("materials.form.plan_prices", language), cancellationToken);
        delivery = (await deliveries.FindAsync(delivery.Id, cancellationToken))!;
        await TellOfficeAsync(delivery, cancellationToken);
        return DeliveryFormOutcome.Posted(delivery);
    }

    /// <summary>One line bound to one request line, with the surplus or shortage against what is still owed on it.</summary>
    private static LineMatch Bind(DeliveryLine line, RequestItem item, decimal qty, string kind, string note, Dictionary<long, decimal> claimed, ref bool surplus)
    {
        decimal already = claimed.GetValueOrDefault(item.Id);
        (decimal over, decimal shortage) = InvoiceMatch.Compare(qty, item.QtyOrdered - item.QtyDelivered - already);
        claimed[item.Id] = already + qty;
        surplus |= over > 0;
        return new LineMatch(
            line.Id,
            new MatchCandidate("req:" + item.Id.ToString(CultureInfo.InvariantCulture), item.PosNo, item.ResourceItemId, item.Id, item.Name, item.Unit, 1),
            item.Id,
            kind,
            1,
            over,
            shortage,
            note);
    }

    /// <summary>
    /// The estimator hears about a delivery the bot posted on its own (plan/16 §11): every office person of the
    /// object gets the document — its lines, their plan prices, who sent it — with «↩️ Скасувати проведення» under
    /// it. Through the outbox, one message per person, so a person on two phones is told once.
    /// </summary>
    private async Task TellOfficeAsync(Delivery delivery, CancellationToken cancellationToken)
    {
        string? requestNumber = await RequestNumberAsync(delivery, cancellationToken);
        foreach (UserInfo person in users.WithRole(RoleCodes.Office).Where(person => person.CanWork && person.CanUseObject(delivery.ObjectId)))
        {
            string? bot = instances.Names.FirstOrDefault(name => instances.Resolve(name).Enabled && menu.Serves(name, ModuleCodes.Materials, person));
            if (bot is null)
            {
                continue;
            }

            Screen card = new(
                string.Empty,
                texts.Resolve("materials.form.office.what", person.Language, delivery.PublicId, requestNumber ?? "—", ObjectName(delivery.ObjectId)),
                texts.Resolve("materials.form.office.next", person.Language))
            {
                Details =
                [
                    .. delivery.Lines.Where(static line => line.Status == DeliveryLineStatuses.Posted).Select(line => texts.Resolve(
                        "materials.form.office.line",
                        person.Language,
                        line.NameInDoc,
                        RequestCards.Amount(line.Qty, person.Language),
                        line.Unit ?? string.Empty,
                        line.PriceKop is { } price ? Formats.Money(price, person.Language) : "—")),
                    texts.Resolve("materials.form.office.total", person.Language, Formats.Money(delivery.RowsTotalKop, person.Language), AuthorName(delivery.ReportedBy)),
                ],
                Inline = [[new ScreenButton(texts.Resolve("materials.form.office.reverse", person.Language), Callbacks.MaterialsCallbacks.Reverse(delivery.Id))]],
            };

            await outbox.EnqueueAsync(
                new Notification
                {
                    Bot = bot,
                    Kind = NotificationKinds.Result,
                    ModuleCode = ModuleCodes.Materials,
                    RecipientUserId = person.Id,
                    Message = renderer.Render(card, person.Language),
                    DedupeKey = string.Create(CultureInfo.InvariantCulture, $"materials:delivery:{delivery.Id}:auto_posted:{person.Id}"),
                },
                cancellationToken);
        }
    }

    /// <summary>
    /// «↩️ Скасувати проведення» (plan/16 §11): the posting is taken back — the document and its posted lines are
    /// <c>reversed</c>, and since everything that counts a delivered quantity reads <c>posted</c>, the request lines
    /// open again on their own. The office's; the foreman is told to send the delivery again if it was real.
    /// </summary>
    public async Task<string> ReverseAsync(long deliveryId, UserInfo actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);

        Delivery? delivery = await deliveries.FindAsync(deliveryId, cancellationToken);
        if (delivery is null || !actor.CanUseObject(delivery.ObjectId))
        {
            return texts.Resolve("callback.expired", actor.Language);
        }

        if (delivery.Status != DeliveryStatuses.Posted)
        {
            return texts.Resolve("materials.form.reverse.not_posted", actor.Language, cards.Status(delivery, actor.Language));
        }

        int reversed = await deliveries.ReverseAsync(delivery.Id, actor.Id, texts.Resolve("materials.form.reverse.reason", Languages.Default, actor.FullName), clock.UtcNow, cancellationToken);
        if (reversed == 0)
        {
            return texts.Resolve("materials.form.reverse.nothing", actor.Language);
        }

        delivery = (await deliveries.FindAsync(delivery.Id, cancellationToken))!;
        await audit.RecordAsync(Audit("materials.delivery_reversed", delivery, actor.Id), cancellationToken);
        await incidents.RecordAsync(
            new AppError(MaterialsEvents.DeliveryReversed, ErrorLevel.Info, $"delivery {delivery.PublicId}: {reversed} line(s) reversed by user {actor.Id}"),
            Context(delivery, actor.Id),
            cancellationToken);

        if (users.FindById(delivery.ReportedBy) is { } reporter)
        {
            await notify.StatusAsync(
                new NotifySubject(ModuleCodes.Materials, MaterialsSubjects.Delivery, delivery.Id, reporter.Id, delivery.ObjectId, delivery.PublicId),
                new StatusEvent("reversed", ProcessingStates.Cancelled, "materials.notify.reversed", [delivery.PublicId, actor.FullName], null),
                cancellationToken);
        }

        return texts.Resolve("materials.form.reverse.done", actor.Language, delivery.PublicId);
    }

    /// <summary>plan/05 §4: whether the office may post a line whose price nobody has typed in yet.</summary>
    public bool AllowsPostWithoutPrice => settings.Resolve<bool>(PriceSetting, null, null);

    /// <summary>What this object is still waiting for — what a manual delivery can be entered against.</summary>
    public Task<IReadOnlyList<OpenRequestItem>> OpenItemsAsync(long objectId, CancellationToken cancellationToken) =>
        requests.OpenItemsAsync(objectId, cancellationToken);

    public Task<Delivery?> FindAsync(long deliveryId, CancellationToken cancellationToken) =>
        deliveries.FindAsync(deliveryId, cancellationToken);

    public Task<Delivery?> FindByFileAsync(string fileUniqueId, CancellationToken cancellationToken) =>
        deliveries.FindByFileAsync(fileUniqueId, cancellationToken);

    public Task<IReadOnlyList<Delivery>> OfDayAsync(long userId, DateOnly day, CancellationToken cancellationToken) =>
        deliveries.OfDayAsync(userId, day, cancellationToken);

    /// <summary>
    /// The photographs of a submission that are on no paper the model found (plan/16 §10: «фото 3 — не накладна»), by
    /// number from 1; empty for a submission read as one paper or typed in, where every page is that paper's.
    /// </summary>
    public async Task<IReadOnlyList<int>> PagesOnNoPaperAsync(Delivery delivery, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);

        if (delivery.Documents.Count == 0)
        {
            return [];
        }

        int pages = (await deliveries.FilesAsync(delivery.Id, cancellationToken)).Count;
        return [.. Enumerable.Range(1, pages).Where(page => !delivery.Documents.Any(paper => page >= paper.FirstPage && page <= paper.LastPage))];
    }

    /// <summary>The request's number, for the card's header.</summary>
    public async Task<string?> RequestNumberAsync(Delivery delivery, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);

        return delivery.RequestId is { } id ? (await requests.FindAsync(id, cancellationToken))?.PublicId : null;
    }

    /// <summary>What each matched line was ordered as, by request item — the card needs the names, not the ids.</summary>
    public async Task<IReadOnlyDictionary<long, string>> OrderedNamesAsync(Delivery delivery, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(delivery);

        Dictionary<long, string> names = [];
        IReadOnlyList<OpenRequestItem> open = await requests.OpenItemsAsync(delivery.ObjectId, cancellationToken);
        foreach (OpenRequestItem item in open)
        {
            names[item.Id] = item.Name;
        }

        foreach (DeliveryLine line in delivery.Lines)
        {
            if (line.RequestItemId is { } id && !names.ContainsKey(id)
                && await requests.FindByItemAsync(id, cancellationToken) is { } request
                && request.Items.FirstOrDefault(item => item.Id == id) is { } found)
            {
                names[id] = found.Name;
            }
        }

        return names;
    }

    public string ObjectName(long objectId) => objects.FindById(objectId)?.Name ?? string.Empty;

    public string AuthorName(long userId) => users.FindById(userId)?.FullName ?? string.Empty;

    private static string Kind(Delivery delivery) =>
        delivery.Source == DeliverySources.Words ? ApprovalKinds.DeliveryByWords : ApprovalKinds.InvoiceReview;

    private async Task<FlowResult> PostedCardAsync(Delivery delivery, string language, CancellationToken cancellationToken)
    {
        IReadOnlyList<(Request Request, HashSet<long> Touched)> counted = await CountedAgainstAsync(delivery, cancellationToken);
        (string key, string name) = Posted(delivery, "materials.delivery.posted");
        return new(
            ProcessingStates.Done,
            texts.Resolve(key, language, name),
            counted.Count == 0
                ? texts.Resolve("materials.delivery.posted.next", language)
                : string.Join("\n", counted.Select(entry => DeliveredSummary(entry.Request, entry.Touched, language))))
        {
            SubjectType = MaterialsSubjects.Delivery,
            SubjectId = delivery.Id,
        };
    }

    /// <summary>
    /// «SON-00045: Цемент М500 — поставлено 40 із 50 мішок» — what the posting did to the request, line by line and
    /// in each line's own unit, for the lines this document was posted against. Until 2026-09-28 it added up every
    /// line of the request, and four bags against a request for bags, tonnes and pieces read «поставлено 4 із 37».
    /// </summary>
    private string DeliveredSummary(Request request, HashSet<long> touched, string language)
    {
        string[] lines =
        [
            .. request.Items
                .Where(item => touched.Contains(item.Id))
                .Select(item => texts.Resolve(
                    "materials.delivery.posted.line",
                    language,
                    item.Name,
                    RequestCards.Amount(item.QtyDelivered, language),
                    RequestCards.Amount(item.QtyOrdered, language),
                    item.Unit)),
        ];

        return lines.Length == 0
            ? texts.Resolve("materials.delivery.posted.next", language)
            : texts.Resolve("materials.delivery.posted.request", language, request.PublicId, string.Join("; ", lines));
    }

    private async Task ResultAsync(Delivery delivery, FlowResult card, CancellationToken cancellationToken)
    {
        if (users.FindById(delivery.ReportedBy) is not { } author)
        {
            return;
        }

        await notify.ResultAsync(
            new NotifySubject(ModuleCodes.Materials, MaterialsSubjects.Delivery, delivery.Id, author.Id, delivery.ObjectId, delivery.PublicId),
            card,
            delivery.CardMessageId,
            cancellationToken);
    }

    /// <summary>
    /// Who is waiting for this material: the foreman whose request it answers, and only failing that the person
    /// who handed the document in. An office user typing a delivery in does not need a message about it.
    /// </summary>
    /// <summary>The document, when it is this person's (SECURITY §3, part 24).</summary>
    private async Task<Delivery?> OwnAsync(long deliveryId, UserInfo actor, CancellationToken cancellationToken)
    {
        Delivery? delivery = await deliveries.FindAsync(deliveryId, cancellationToken);
        if (delivery is null)
        {
            return null;
        }

        if (delivery.ReportedBy != actor.Id)
        {
            await incidents.RecordAsync(
                new AppError(CoreEvents.CallbackRefused, ErrorLevel.Notice, $"delivery {delivery.PublicId} of user {delivery.ReportedBy} pressed by user {actor.Id}"),
                Context(delivery, actor.Id),
                cancellationToken);
            return null;
        }

        return delivery;
    }

    private static IncidentContext Context(Delivery delivery, long? actorUserId) =>
        new(
            ModuleCodes.Materials,
            "uk",
            CorrelationScope.Id ?? Guid.Empty,
            null,
            null,
            actorUserId ?? delivery.ReportedBy,
            delivery.ObjectId,
            MaterialsSubjects.Delivery,
            delivery.Id);

    private static AuditRecord Audit(string action, Delivery delivery, long actorUserId) =>
        new(
            action,
            "materials.deliveries",
            delivery.Id.ToString(CultureInfo.InvariantCulture),
            actorUserId,
            null,
            ModuleCodes.Materials,
            delivery.ObjectId,
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["public_id"] = delivery.PublicId,
                ["doc_no"] = delivery.DocNo,
                ["lines"] = delivery.Lines.Count.ToString(CultureInfo.InvariantCulture),
            },
            CorrelationScope.Id ?? Guid.Empty);

    /// <summary>A price in kopecks times a quantity, as money is rounded: to the nearest kopeck, halves away from zero — not cut off (until 2026-10-02 1,5 × 3,33 ₴ was 4,99 ₴).</summary>
    internal static class Money
    {
        public static long Sum(long priceKop, decimal qty) => (long)Math.Round(priceKop * qty, MidpointRounding.AwayFromZero);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Delivery {PublicId} submitted: object {ObjectId}, {Pages} page(s)")]
    private static partial void LogSubmitted(ILogger logger, string publicId, long objectId, int pages);

    [LoggerMessage(Level = LogLevel.Information, Message = "Delivery {PublicId}: {Lines} line(s) posted")]
    private static partial void LogPosted(ILogger logger, string publicId, int lines);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Delivery {PublicId} exists but the office could not be asked: {Code}")]
    private static partial void LogApprovalRefused(ILogger logger, string publicId, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Delivery {PublicId}: Telegram did not hand page {PageNo} over")]
    private static partial void LogPageLost(ILogger logger, string publicId, int pageNo);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Delivery {PublicId}: page {PageNo} was refused by the platform with {Code}")]
    private static partial void LogPageRefused(ILogger logger, string publicId, int pageNo, string code);

    /// <summary>What the job carries: one id, and nothing a person wrote.</summary>
    private sealed record JobPayload(long Id);
}
