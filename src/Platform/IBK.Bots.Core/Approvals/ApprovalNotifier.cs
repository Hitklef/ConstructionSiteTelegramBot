using System.Globalization;
using System.Text.Json;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Data.Approvals;
using IBK.Bots.Core.Data.Dispatch;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Modules;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Approvals;

/// <summary>
/// Who hears about a decision, and what their phone shows afterwards (plan/25 §4, NOTIFICATIONS §7). Three
/// obligations, and each is a thing people notice when it is missing:
/// <list type="bullet">
/// <item>everybody who <i>can</i> decide is asked, and asked once — the card goes to every active holder of the
/// role, capped at ten, because a role with thirty people is a role chat, not thirty private messages;</item>
/// <item>a card that has been decided stops being an offer — every copy is edited into the record of what happened
/// and who did it, so nobody presses a button that means nothing;</item>
/// <item>whoever submitted the thing is told, in their own language, what became of it — the whole reason they
/// waited.</item>
/// </list>
/// </summary>
public sealed partial class ApprovalNotifier(
    ApprovalStore store,
    NotificationStore sentMessages,
    ApprovalHandlerRegistry handlers,
    MainMenuComposer menu,
    ScreenRenderer renderer,
    IBotInstanceCatalog instances,
    IUserDirectory users,
    INotifications outbox,
    IBotSender sender,
    ISettings settings,
    ITexts texts,
    IClock clock,
    ILogger<ApprovalNotifier> logger) : IApprovalNotifier
{
    /// <summary>Beyond this many assignees the platform stops writing to people and writes to the role's chat.</summary>
    public const int FanOutCap = 10;

    /// <summary>Where a role reads its summaries; <c>approvals.role_chat.office</c> is the one release 1 has.</summary>
    public static string RoleChatSetting(string roleCode) => "approvals.role_chat." + roleCode;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Sends the card to everyone who can take this decision.</summary>
    public async Task AnnounceAsync(Approval approval, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(approval);

        if (handlers.Find(approval.Kind) is not { } handler)
        {
            return;
        }

        IReadOnlyList<UserInfo> assignees = Assignees(approval);
        if (assignees.Count > FanOutCap)
        {
            await SummariseAsync(approval, assignees.Count, cancellationToken);
            return;
        }

        foreach (UserInfo person in assignees)
        {
            if (Bot(approval.ModuleCode, person) is not { } bot)
            {
                continue;
            }

            Screen card = await handler.RenderCardAsync(approval, person, person.Language, cancellationToken);
            await outbox.EnqueueAsync(
                new Notification
                {
                    Bot = bot,
                    Kind = NotificationKinds.Approval,
                    ModuleCode = approval.ModuleCode,
                    RecipientUserId = person.Id,
                    Message = renderer.Render(Decorate(card, approval, person.Language), person.Language),
                    DedupeKey = CardKey(approval, person.Id),
                    CorrelationId = approval.CorrelationId,
                },
                cancellationToken);
        }

        LogAnnounced(logger, approval.Kind, approval.Id, assignees.Count);
    }

    /// <summary>
    /// The decision is taken: every card becomes the record of it, and the person who submitted the thing is told.
    /// Failures here are logged and swallowed — the decision is already true, and an unsent message is the outbox's
    /// problem to retry, not a reason to leave the two halves disagreeing.
    /// </summary>
    public async Task SettleAsync(Approval approval, long? actorUserId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(approval);

        await RefreshCardsAsync(approval, cancellationToken);
        await TellRequesterAsync(approval, actorUserId, cancellationToken);
    }

    /// <summary>Remembers where a card was drawn, so the decision can edit it later.</summary>
    private async Task RememberCardAsync(long approvalId, CardRef reference, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reference);

        List<CardRef> refs = [.. await CardsAsync(approvalId, cancellationToken)];
        refs.RemoveAll(existing => existing.UserId == reference.UserId);
        refs.Add(reference);
        await store.SaveCardRefsAsync(approvalId, JsonSerializer.Serialize(refs, Json), cancellationToken);
    }

    /// <summary>Everybody this decision was put to: one named person, or every active holder of the role.</summary>
    private IReadOnlyList<UserInfo> Assignees(Approval approval)
    {
        ArgumentNullException.ThrowIfNull(approval);

        if (approval.AssignedUserId is { } assignee)
        {
            return users.FindById(assignee) is { CanWork: true } person ? [person] : [];
        }

        return [.. users.WithRole(approval.AssignedRole).Where(static person => person.CanWork)];
    }

    /// <summary>
    /// One approval as the person deciding it should see it right now: the module's own card, plus Core's buttons
    /// while it is open and the outcome line once it is not. The office queue of part 17 draws exactly this, so a
    /// card read in the queue and the same card sent when the decision was asked for can never say two things.
    /// Returns <see langword="null"/> when no module in this binary answers for the kind.
    /// </summary>
    private async Task<Screen?> CardAsync(Approval approval, UserInfo viewer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(approval);
        ArgumentNullException.ThrowIfNull(viewer);

        if (handlers.Find(approval.Kind) is not { } handler)
        {
            return null;
        }

        Screen card = await handler.RenderCardAsync(approval, viewer, viewer.Language, cancellationToken);
        return approval.IsOpen
            ? Decorate(card, approval, viewer.Language)
            : card with { Inline = [], Next = Outcome(approval, viewer.Language) };
    }

    /// <summary>
    /// Draws one approval into a chat and remembers where, so a later decision edits that copy instead of leaving
    /// it lying there saying something that is no longer true. This is what the office queue does when somebody
    /// opens an entry (plan/17 §4): the card the queue shows and the card the announcement sent are the same card,
    /// drawn by the same code, and both are refreshed by the same decision.
    /// </summary>
    public async Task<bool> ShowAsync(Approval approval, UserInfo viewer, string bot, long chatId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(approval);
        ArgumentNullException.ThrowIfNull(viewer);

        if (await CardAsync(approval, viewer, cancellationToken) is not { } card)
        {
            return false;
        }

        SendResult sent = await sender.SendNowAsync(bot, chatId, renderer.Render(card, viewer.Language), cancellationToken);
        if (sent.MessageId is not { } messageId)
        {
            return false;
        }

        if (approval.IsOpen)
        {
            await RememberCardAsync(approval.Id, new CardRef(viewer.Id, chatId, messageId), cancellationToken);
        }

        return true;
    }

    /// <summary>Core's own three buttons under the module's card; ✏️ only when the kind can be corrected at all.</summary>
    private Screen Decorate(Screen card, Approval approval, string language)
    {
        IApprovalHandler? handler = handlers.Find(approval.Kind);
        List<ScreenButton> buttons =
        [
            new(texts.Resolve(handler?.ApproveCaptionKey ?? "approval.approve", language), ApprovalCallbacks.Approve(approval.Id)),
        ];

        if (handler?.CorrectionFlow(approval) is not null)
        {
            buttons.Add(new ScreenButton(texts.Resolve("approval.correct", language), ApprovalCallbacks.Correct(approval.Id)));
        }

        buttons.Add(new ScreenButton(texts.Resolve("approval.reject", language), ApprovalCallbacks.Reject(approval.Id)));
        return card with { Inline = [buttons], Fresh = true };
    }

    /// <summary>
    /// Edits every copy of the card into what happened: the ones the queue drew (remembered by
    /// <see cref="RememberCardAsync"/>) and the ones the announcement sent through the outbox, which know their
    /// message only once they have gone out. Until 2026-09-28 only the first kind were edited, and the card that had
    /// arrived by itself kept offering ✅ and ❌ for a decision already taken. A card that cannot be edited any more —
    /// deleted, too old — is not worth failing over: the queue screen and the requester's message still tell the truth.
    /// </summary>
    private async Task RefreshCardsAsync(Approval approval, CancellationToken cancellationToken)
    {
        List<CardRef> cards = [.. await CardsAsync(approval.Id, cancellationToken)];
        foreach (SentNotification sent in await sentMessages.SentForKeyPrefixAsync(CardKeyPrefix(approval), cancellationToken))
        {
            if (sent.RecipientUserId is not { } userId
                || (sent.ChatId ?? users.FindById(userId)?.TelegramUserId) is not { } chatId
                || sent.MessageId is <= 0 or > int.MaxValue
                || cards.Exists(card => card.ChatId == chatId && card.MessageId == (int)sent.MessageId))
            {
                continue;
            }

            cards.Add(new CardRef(userId, chatId, (int)sent.MessageId));
        }

        if (cards.Count == 0 || handlers.Find(approval.Kind) is not { } handler)
        {
            return;
        }

        foreach (CardRef card in cards)
        {
            if (users.FindById(card.UserId) is not { } person || Bot(approval.ModuleCode, person) is not { } bot)
            {
                continue;
            }

            Screen settled = await handler.RenderCardAsync(approval, person, person.Language, cancellationToken);
            await sender.EditAsync(
                bot,
                card.ChatId,
                card.MessageId,
                renderer.Render(settled with { Inline = [], Next = Outcome(approval, person.Language) }, person.Language),
                cancellationToken);
        }

        await store.RecordEventAsync(approval.Id, null, ApprovalActions.Refreshed, null, clock.UtcNow, cancellationToken);
    }

    /// <summary>The line every settled card ends on: what was decided, by whom, at what time.</summary>
    public string Outcome(Approval approval, string language)
    {
        ArgumentNullException.ThrowIfNull(approval);

        string who = approval.DecidedBy is { } id && users.FindById(id) is { } person ? person.FullName : string.Empty;
        string at = approval.DecidedAt is { } moment ? Formats.Time(moment) : string.Empty;
        string key = handlers.Find(approval.Kind)?.SettledKey(approval.Status) ?? "approval.settled." + approval.Status;
        return texts.Resolve(key, language, who, at);
    }

    /// <summary>The answer the person who submitted it has been waiting for.</summary>
    private async Task TellRequesterAsync(Approval approval, long? actorUserId, CancellationToken cancellationToken)
    {
        if (users.FindById(approval.RequestedBy) is not { } requester || Bot(approval.ModuleCode, requester) is not { } bot)
        {
            return;
        }

        // Nobody needs to be told what they themselves just did.
        if (actorUserId == requester.Id)
        {
            return;
        }

        // What was decided comes first — the card's own line, «Заявка SON-00045 з обʼєкта «…»». A foreman with three
        // requests open cannot tell which one «✅ Провів …» is about, and until 2026-09-28 that line was all he got.
        string language = requester.Language;
        List<string> lines = [];
        IApprovalHandler? handler = handlers.Find(approval.Kind);
        string? own = handler is null ? null : await handler.RequesterMessageAsync(approval, requester, language, cancellationToken);
        if (own is { Length: 0 })
        {
            // The module tells the requester itself; one decision is one message, not two.
            return;
        }

        if (own is { Length: > 0 })
        {
            // The kind says it in its own words — a request approved with dates is told the dates (plan/25 §10).
            lines.Add(own);
        }
        else
        {
            if (handler is not null
                && (await handler.RenderCardAsync(approval, requester, language, cancellationToken)).What is { Length: > 0 } what)
            {
                lines.Add(what);
            }

            lines.Add(Outcome(approval, language));
            if (!string.IsNullOrWhiteSpace(approval.Comment))
            {
                lines.Add(texts.Resolve("approval.reason", language, approval.Comment));
            }
        }

        await outbox.EnqueueAsync(
            new Notification
            {
                Bot = bot,
                Kind = NotificationKinds.StatusEvent,
                ModuleCode = approval.ModuleCode,
                RecipientUserId = requester.Id,
                Message = new OutgoingMessage(string.Join("\n", lines)),
                DedupeKey = OutcomeKey(approval),
                CorrelationId = approval.CorrelationId,
            },
            cancellationToken);
    }

    /// <summary>
    /// Too many people to write to privately: one line to the role's chat, when an admin has set one. When none is
    /// set nothing is sent, and the approval waits in the queue screen — which is the honest outcome of a
    /// configuration nobody finished, rather than thirty messages.
    /// </summary>
    private async Task SummariseAsync(Approval approval, int assignees, CancellationToken cancellationToken)
    {
        if (settings.ResolveRaw(RoleChatSetting(approval.AssignedRole)) is not { Length: > 0 } raw
            || !long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long chatId)
            || instances.Names.FirstOrDefault(name => instances.Resolve(name).Enabled) is not { } bot)
        {
            LogNoRoleChat(logger, approval.AssignedRole, approval.Id, assignees);
            return;
        }

        string language = Languages.Default;
        await outbox.EnqueueAsync(
            new Notification
            {
                Bot = bot,
                Kind = NotificationKinds.Approval,
                ModuleCode = approval.ModuleCode,
                ChatId = chatId,
                Message = new OutgoingMessage(texts.Resolve(
                    "approval.role_summary",
                    language,
                    approval.Id,
                    assignees.ToString(CultureInfo.InvariantCulture))),
                DedupeKey = SummaryKey(approval),
                CorrelationId = approval.CorrelationId,
            },
            cancellationToken);
    }

    private async Task<IReadOnlyList<CardRef>> CardsAsync(long approvalId, CancellationToken cancellationToken)
    {
        string? stored = await store.CardRefsAsync(approvalId, cancellationToken);
        if (string.IsNullOrWhiteSpace(stored))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<CardRef>>(stored, Json) ?? [];
        }
        catch (JsonException)
        {
            // A row written by a version that shaped this differently; the cards simply are not refreshed.
            return [];
        }
    }

    /// <summary>The bot this person would read it on: one that shows the module the approval belongs to.</summary>
    private string? Bot(string moduleCode, UserInfo person) =>
        instances.Names.FirstOrDefault(name =>
            instances.Resolve(name).Enabled
            && menu.Serves(name, moduleCode, person));

    /// <summary><c>&lt;module&gt;:approval:&lt;id&gt;:card:&lt;recipient&gt;</c> — one card per person, however often we ask.</summary>
    public static string CardKey(Approval approval, long recipient)
    {
        ArgumentNullException.ThrowIfNull(approval);
        return string.Create(CultureInfo.InvariantCulture, $"{CardKeyPrefix(approval)}{recipient}");
    }

    /// <summary>What every card key of one approval starts with.</summary>
    private static string CardKeyPrefix(Approval approval) =>
        string.Create(CultureInfo.InvariantCulture, $"{approval.ModuleCode}:approval:{approval.Id}:card:");

    /// <summary>
    /// <c>&lt;module&gt;:approval:&lt;id&gt;:summary</c> — the role chat's one line. It is deliberately not a card key:
    /// a summary is not a card, and counting it as one would have made "how many people were written to?" a lie.
    /// </summary>
    public static string SummaryKey(Approval approval)
    {
        ArgumentNullException.ThrowIfNull(approval);
        return string.Create(CultureInfo.InvariantCulture, $"{approval.ModuleCode}:approval:{approval.Id}:summary");
    }

    /// <summary><c>&lt;module&gt;:approval:&lt;id&gt;:outcome</c> — the requester hears the result once.</summary>
    public static string OutcomeKey(Approval approval)
    {
        ArgumentNullException.ThrowIfNull(approval);
        return string.Create(CultureInfo.InvariantCulture, $"{approval.ModuleCode}:approval:{approval.Id}:outcome");
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Approval {Kind} (#{ApprovalId}) sent to {Count} assignee(s)")]
    private static partial void LogAnnounced(ILogger logger, string kind, long approvalId, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Role {Role} has {Count} members and no approvals.role_chat.<role>; approval #{ApprovalId} was not announced")]
    private static partial void LogNoRoleChat(ILogger logger, string role, long approvalId, int count);
}

/// <summary>
/// What the callback handler needs from the notifier, as an interface so the two can be built in either order — the
/// handler answers presses, the notifier draws and refreshes cards, and each needs the other.
/// </summary>
public interface IApprovalNotifier
{
    Task AnnounceAsync(Approval approval, CancellationToken cancellationToken);

    /// <summary>Draws that card into a chat and remembers it, so a decision refreshes this copy too.</summary>
    Task<bool> ShowAsync(Approval approval, UserInfo viewer, string bot, long chatId, CancellationToken cancellationToken);

    Task SettleAsync(Approval approval, long? actorUserId, CancellationToken cancellationToken);


    string Outcome(Approval approval, string language);
}
