using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Reminders;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Core.Modules;
using IBK.Bots.Core.Ui;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Conversation;

/// <summary>What became of an attempt to start a flow from outside the menu (plan/10 §4).</summary>
public enum StartOutcome
{
    /// <summary>The flow is open on the person's phone.</summary>
    Started,

    /// <summary>Something else is already underway in that chat; the caller asks whether to keep it.</summary>
    Busy,

    /// <summary>No such flow in this version, or this person may not start it.</summary>
    Refused,
}

/// <summary>
/// The one handler the dispatcher delivers to (plan/08 §5). Everything a person does arrives here and leaves as a
/// screen, and the order of the decisions is the design:
/// <list type="number">
/// <item>who is this — an unknown account never gets past onboarding, and learns nothing about who is known;</item>
/// <item>is this a command — <c>/start</c> and <c>/help</c> work from anywhere, including from inside a flow;</item>
/// <item>is this chat in the middle of something — if not, the main menu; if so, that flow's current step;</item>
/// <item>does the input belong to the step — if not, one line of help and the same screen again, never silence and
/// never a scolding (UI_KIT §1.4).</item>
/// </list>
/// The engine renders the current screen <b>before</b> reading the input, because that screen is what the person is
/// looking at: its buttons are the only captions that may be understood, and it is what has to be shown again when
/// something else arrives. That one decision is why there is no global caption table anywhere in the platform.
/// </summary>
public sealed partial class ConversationEngine(
    FlowRegistry flows,
    MainMenuComposer menu,
    DraftStore drafts,
    ScreenRenderer renderer,
    InputReader reader,
    Screens screens,
    Onboarding onboarding,
    IBotSender sender,
    BotRegistry bots,
    IUserDirectory users,
    IObjectDirectory objects,
    ISettings settings,
    IUserAdministration people,
    Notifications.BlockedUsers blocked,
    // Taken lazily for the reason parts 13, 15, 17 and 20 each took something lazily: the notifier reaches the menu,
    // the menu reaches the registry, and the registry is built from the flows this engine runs. Nothing tells
    // anybody anything while the container is being built, so the circle is not one.
    Lazy<Abstractions.Notifications.INotifyUser> notices,
    Lazy<IJobs> queue,
    ITexts texts,
    IClock clock,
    MiniApp.MiniAppTickets tickets,
    ILogger<ConversationEngine> logger) : IUpdateHandler, IDraftAdministration
{
    /// <summary>How many steps may pass themselves through on entry before the engine calls it a loop.</summary>
    private const int MaximumAutomaticSteps = 8;

    /// <summary>How long a chat may sit on one step before the sweeper discards the draft.</summary>
    public const string IdleSetting = "draft.idle_minutes";

    /// <summary>
    /// Whichever module's flow this chat is in, or — for a button press outside any conversation (✅ on a card) — the
    /// module the button's prefix belongs to (plan/07 §4); what the dispatcher counts the update against.
    /// </summary>
    public string ModuleFor(IncomingUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);

        long? botId = bots.Find(update.Bot);
        if (botId is { } id && drafts.Peek(id, update.ChatId) is { } state)
        {
            return state.ModuleCode;
        }

        return update.Callback is { } callback && CallbackData.TryParse(callback.Data, out CallbackData? data)
            ? CallbackPrefixes.ModuleOf(data.Prefix)
            : ModuleCodes.Core;
    }

    /// <summary>
    /// Whether an inline button was pressed under the screen this chat is on. A form is sent again after every answer,
    /// so the chat keeps older copies with their buttons; a press on one of those must not act on whatever step is on
    /// screen now (2026-09-28, the admin panel's forms).
    /// </summary>
    public bool IsOnScreen(IncomingUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);

        long? botId = bots.Find(update.Bot);
        return botId is { } id
            && update.Callback is { } callback
            && drafts.Peek(id, update.ChatId) is { ScreenMessageId: { } shown }
            && shown == callback.MessageId;
    }

    /// <summary>The bootstrap command of plan/21 §4: "which chat is this?", answered only to an administrator.</summary>
    public const string ChatIdCommand = "chatid";

    public async Task HandleAsync(IncomingUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);

        long botId = bots.Require(update.Bot);
        UserInfo? person = users.FindByTelegramUserId(update.TelegramUserId);
        string language = Onboarding.LanguageOf(person, update);

        // /chatid comes before onboarding on purpose: it is the one command whose whole job is to be usable in a
        // group the bot has just been added to (plan/21 §4), and it answers only an administrator, so a group full of
        // other people cannot make the bot say anything by typing it.
        if (update.Command is { Name: ChatIdCommand })
        {
            if (person is { IsAdmin: true })
            {
                await SendAsync(update.Bot, update.ChatId, screens.ChatId(update.ChatId, language), language, null, cancellationToken);
            }

            return;
        }

        // A group is a room the bot writes to and never reads from (SECURITY §4, plan/06 §4): the monitoring group
        // hears what went wrong, and nothing anybody says there is input — not even an administrator's, whose
        // message would otherwise open the menu in front of everybody. A draft the chat somehow owns is dropped
        // without a word, so that the idle sweeper does not come back to post a menu into the group when it expires.
        if (update.IsGroup)
        {
            await drafts.ClearAsync(botId, update.ChatId, cancellationToken);
            return;
        }

        if (person is null || !person.CanWork)
        {
            await OnboardAsync(update, botId, language, cancellationToken);
            return;
        }

        if (update.Command is { Name: "start" })
        {
            // The one moment somebody who blocked the bot tells us they are back (NOTIFICATIONS §6).
            await blocked.WelcomeBackAsync(person, cancellationToken);
            await drafts.ClearAsync(botId, update.ChatId, cancellationToken);
            await SendAsync(update.Bot, update.ChatId, Menu(update.Bot, person, language, legend: true), language, null, cancellationToken);
            return;
        }

        if (update.Command is { Name: "help" })
        {
            await SendAsync(update.Bot, update.ChatId, screens.Help(language), language, null, cancellationToken);
            return;
        }

        DraftState? state = await drafts.FindAsync(update.Bot, botId, update.ChatId, cancellationToken);
        if (state is null)
        {
            await MenuAsync(update, person, language, botId, cancellationToken);
            return;
        }

        await StepAsync(update, state, person, language, botId, cancellationToken);
    }

    public async Task<DraftSnapshot?> FindAsync(string bot, long chatId, CancellationToken cancellationToken = default)
    {
        long? botId = bots.Find(bot);
        if (botId is null)
        {
            return null;
        }

        DraftState? state = await drafts.FindAsync(bot, botId.Value, chatId, cancellationToken);
        return state is null ? null : new DraftSnapshot(state.ModuleCode, state.FlowCode, state.StepCode, state.Draft);
    }

    /// <summary>Clears one chat's draft and shows the menu; what the admin screen of part 18 calls.</summary>
    public async Task<bool> ResetAsync(string bot, long chatId, CancellationToken cancellationToken = default)
    {
        long botId = bots.Require(bot);
        DraftState? state = await drafts.FindAsync(bot, botId, chatId, cancellationToken);
        if (state is null)
        {
            return false;
        }

        UserInfo? person = state.UserId is { } id ? users.FindById(id) : null;
        string language = person?.Language ?? Languages.Default;
        await drafts.ClearAsync(botId, chatId, cancellationToken);
        Screen menu = Menu(bot, person, language) with { Hint = texts.Resolve("draft.reset_by_admin", language) };
        await SendAsync(bot, chatId, menu, language, null, cancellationToken);
        return true;
    }

    /// <summary>
    /// Starts a flow in a chat that did not ask for it in the menu (plan/10 §4): what "👷 Подати зараз" under a
    /// reminder does, with the object already filled in. Two things make this safe rather than convenient:
    /// the person is authorised here against the registry and the settings, exactly as in the menu — a button kept
    /// from before an admin took their access away is still only a button — and a conversation that is already
    /// underway is never overwritten. Whoever asked gets told which of the two happened and says what to do next.
    /// </summary>
    /// <param name="bot">The bot instance whose chat this is.</param>
    /// <param name="chatId">The chat to open it in.</param>
    /// <param name="person">Who it is for; authorised here, not by whoever asked.</param>
    /// <param name="start">The flow and what is already known about it.</param>
    /// <param name="replaceDraft">Discard whatever is open first; the answer to "почати заново".</param>
    /// <param name="suspendOpenDraft">
    /// Put whatever is open aside and come back to it when this flow finishes (part 13): a correction opened from a
    /// card returns the person to the step they were on, with everything they had filled in. 🏠 still drops both.
    /// </param>
    /// <param name="cancellationToken">The usual.</param>
    public async Task<StartOutcome> StartFlowAsync(
        string bot,
        long chatId,
        UserInfo person,
        FlowStart start,
        bool replaceDraft = false,
        bool suspendOpenDraft = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(person);
        ArgumentNullException.ThrowIfNull(start);

        long botId = bots.Require(bot);
        string language = person.Language;
        if (flows.Find(start.FlowCode) is not { } flow || !menu.CanStart(bot, person, flow))
        {
            return StartOutcome.Refused;
        }

        DraftState? open = await drafts.FindAsync(bot, botId, chatId, cancellationToken);
        if (open is not null && !replaceDraft && !suspendOpenDraft)
        {
            return StartOutcome.Busy;
        }

        if (open is not null)
        {
            await drafts.ClearAsync(botId, chatId, cancellationToken);
        }

        DraftState state = new()
        {
            Bot = bot,
            ChatId = chatId,
            UserId = person.Id,
            ModuleCode = flow.ModuleCode,
            FlowCode = flow.Code,
            StepCode = flow.Steps[0].Code,
            StartedAt = clock.UtcNow,
        };

        // A suspended conversation travels inside the new draft: one row per chat stays one row per chat. The same
        // flow opened again — ❌ on a second card while the first card's reason is still unwritten — replaces itself
        // and keeps what it was going to return to, so the office's queue is not lost between two cards.
        if (open is not null && suspendOpenDraft && !replaceDraft)
        {
            string? carried = open.FlowCode == flow.Code
                ? open.Draft.Get<string>(SuspendedConversation.Key)
                : SuspendedConversation.From(open).ToJson();
            if (carried is not null)
            {
                state.Draft.Set(SuspendedConversation.Key, carried);
            }
        }

        // Opened on an object the caller already knows (a reminder about one site, a card): the picker skips itself
        // once, so «👷 Подати зараз» lands on the day rather than asking which object the reminder was about.
        if (start.ObjectId is { } objectId && person.CanUseObject(objectId))
        {
            state.Draft.ObjectId = objectId;
            state.Draft.Set(FlowDraft.PresetObjectKey, true);
        }

        foreach ((string key, string value) in start.Values ?? new Dictionary<string, string>(StringComparer.Ordinal))
        {
            state.Draft.Set(key, value);
        }

        await EnterAsync(state, person, language, botId, hint: null, cancellationToken);
        return StartOutcome.Started;
    }

    /// <summary>
    /// Draws the step the chat is on again — the "продовжуємо" half of the unfinished-conversation question.
    /// <see langword="false"/> when there is nothing open any more, which a caller answers with the menu.
    /// </summary>
    public async Task<bool> ResumeAsync(string bot, long chatId, CancellationToken cancellationToken = default)
    {
        long botId = bots.Require(bot);
        DraftState? state = await drafts.FindAsync(bot, botId, chatId, cancellationToken);
        if (state is null || state.UserId is not { } userId || users.FindById(userId) is not { } person)
        {
            return false;
        }

        if (flows.FindStep(state.FlowCode, state.StepCode) is not { } step)
        {
            return false;
        }

        Screen screen = await step.RenderAsync(Context(state, person, person.Language), cancellationToken);
        await ShowAsync(state, screen, person.Language, botId, cancellationToken);
        return true;
    }

    /// <summary>Sends the main menu to one chat; what Core's own inline buttons do when they are pressed.</summary>
    public async Task ShowMenuAsync(string bot, long chatId, long userId, string language, bool legend, CancellationToken cancellationToken)
    {
        long botId = bots.Require(bot);
        await drafts.ClearAsync(botId, chatId, cancellationToken);
        await SendAsync(bot, chatId, Menu(bot, users.FindById(userId), language, legend), language, null, cancellationToken);
    }

    /// <summary>The main menu of this bot for this person: the modules they may use, and Help.</summary>
    public Screen Menu(string bot, UserInfo? person, string language, bool legend = false) =>
        person is null
            ? screens.Help(language)
            : screens.MainMenu(menu.Compose(bot, person), person, language, legend);

    private async Task OnboardAsync(IncomingUpdate update, long botId, string language, CancellationToken cancellationToken)
    {
        Onboarding.Outcome outcome = await onboarding.HandleAsync(update, language, cancellationToken);
        if (outcome.User is not { } bound)
        {
            await SendAsync(update.Bot, update.ChatId, outcome.Screen, language, null, cancellationToken);
            return;
        }

        // The account is bound: from here on this is an ordinary person, and their first screen is the menu with
        // the legend under it — the only time the legend is shown without being asked for (UI_KIT §3).
        string chosen = Onboarding.LanguageOf(null, update);
        if (chosen != bound.Language)
        {
            await people.UpdateAsync(bound.Id, new UserEdit(Language: chosen), actorUserId: null, cancellationToken);
        }

        await drafts.ClearAsync(botId, update.ChatId, cancellationToken);
        Screen welcome = Menu(update.Bot, bound, chosen, legend: true) with { Hint = texts.Resolve("onboarding.welcome", chosen, bound.FullName) };
        await SendAsync(update.Bot, update.ChatId, welcome, chosen, null, cancellationToken);

        // "Your invitation was accepted" — the one message the administrator who issued it actually wants, and the
        // only reason an invitation is a row rather than a link somebody typed out by hand (plan/18 §4).
        // An administrator who was created before they ever started the bot has a monitoring-group link waiting for
        // them; the job did nothing at the time because there was nobody to send to (plan/18 §4).
        if (bound.IsAdmin)
        {
            await queue.Value.EnqueueAsync(MasterData.UserAdministration.MonitoringInviteFor(bound.Id), cancellationToken);
        }

        if (outcome.Invite is { CreatedBy: { } issuer })
        {
            await notices.Value.ServiceNoticeAsync(issuer, update.Bot, "invite.accepted", [bound.FullName], cancellationToken);
        }
    }

    /// <summary>The person is in the menu: either they chose a flow, or they are told what the menu is for.</summary>
    private async Task MenuAsync(IncomingUpdate update, UserInfo person, string language, long botId, CancellationToken cancellationToken)
    {
        Screen screen = Menu(update.Bot, person, language);

        // The menu takes text, not because it does anything with it, but because "тут лише кнопки" is the wrong
        // sentence here: a person who typed their expense into the menu needs to be told where that belongs, and the
        // reader cannot know that. Everything else it refuses, and its refusals are the right ones.
        ReadResult read = reader.Read(update, StepInput.Text, renderer.Options(screen, language), language);

        if (read.Input?.Button is { } action)
        {
            if (action == Screens.HelpAction)
            {
                await SendAsync(update.Bot, update.ChatId, screens.Help(language), language, null, cancellationToken);
                return;
            }

            // Authorised here, against the registry and the settings, and never against what the button said: a
            // caption from a keyboard somebody kept from before an admin took their access away is still a caption.
            if (action.StartsWith(Screens.FlowPrefix, StringComparison.Ordinal)
                && flows.Find(action[Screens.FlowPrefix.Length..]) is { } flow
                && menu.CanStart(update.Bot, person, flow))
            {
                await StartAsync(flow, update, person, language, botId, cancellationToken);
                return;
            }
        }

        // Anything else in the menu is answered with one line that says where that input does belong (UI_KIT §5).
        string hint = update.Kind switch
        {
            IncomingKind.Photo or IncomingKind.Document => texts.Resolve("menu.hint.photo", language),
            _ when read.Input is not null => texts.Resolve("menu.hint.text", language),
            _ => read.Hint ?? texts.Resolve("menu.hint.text", language),
        };
        await SendAsync(update.Bot, update.ChatId, screen with { Hint = hint }, language, null, cancellationToken);
    }

    private async Task StartAsync(IFlow flow, IncomingUpdate update, UserInfo person, string language, long botId, CancellationToken cancellationToken)
    {
        DraftState state = new()
        {
            Bot = update.Bot,
            ChatId = update.ChatId,
            UserId = person.Id,
            ModuleCode = flow.ModuleCode,
            FlowCode = flow.Code,
            StepCode = flow.Steps[0].Code,
            StartedAt = clock.UtcNow,
        };

        await EnterAsync(state, person, language, botId, hint: null, cancellationToken);
    }

    /// <summary>One update against the step this chat is on.</summary>
    private async Task StepAsync(IncomingUpdate update, DraftState state, UserInfo person, string language, long botId, CancellationToken cancellationToken)
    {
        if (flows.FindStep(state.FlowCode, state.StepCode) is not { } step)
        {
            // A deployment removed the flow this person was in. Nobody is left inside it.
            LogUnknownStep(logger, state.FlowCode, state.StepCode);
            await drafts.ClearAsync(botId, state.ChatId, cancellationToken);
            await SendAsync(update.Bot, state.ChatId, Menu(update.Bot, person, language) with { Hint = texts.Resolve("draft.gone", language) }, language, null, cancellationToken);
            return;
        }

        // The person's own message is the last one in the chat now, so whatever answers it goes below it: a card edited
        // in place would change above their text, out of sight (2026-09-28 — a form answered by a typed name). A press
        // on a button under the card leaves the card where it is, and that card is the one edited.
        if (update.Callback is null)
        {
            state.ScreenMessageId = null;
        }

        FlowContext context = Context(state, person, language);
        Screen screen = await step.RenderAsync(context, cancellationToken);
        ReadResult read = reader.Read(update, step.Accepts, renderer.Options(screen, language), language);
        if (read.Input is not { } input)
        {
            await ShowAsync(state, screen with { Hint = read.Hint }, language, botId, cancellationToken);
            return;
        }

        switch (input.Button)
        {
            case ScreenRenderer.MenuAction:
                await LeaveAsync(state, person, language, botId, cancellationToken);
                return;

            case ScreenRenderer.BackAction when state.Question is { } pending:
                // A question that is waiting has priority over going back (UI_KIT §4): the person is asked again
                // rather than dropped a step earlier with the answer still missing. 🏠 always works, above.
                await ShowAsync(state, screen with { Hint = pending.Question }, language, botId, cancellationToken);
                return;

            case ScreenRenderer.BackAction:
                await BackAsync(state, person, language, botId, cancellationToken);
                return;

            default:
                break;
        }

        string before = state.Draft.ToJson();
        try
        {
            StepResult result = await step.HandleAsync(context, input, cancellationToken);
            if (!state.Draft.Fits)
            {
                // A draft is the middle of a sentence, not a filing cabinet (plan/08 §8).
                LogDraftTooBig(logger, state.FlowCode, state.StepCode);
                state.Draft.Restore(before);
                await ShowAsync(state, screen with { Hint = texts.Resolve("draft.too_big", language) }, language, botId, cancellationToken);
                return;
            }

            state.Question = result.Outcome == StepOutcome.Stay
                ? Remember(context, state.Question)
                : Remember(context, null);

            // What follows is drawn for the person as the step has left them: an administrator who has just chosen
            // another language on his own card reads the card it returns to in that language, not in the one the
            // button was pressed in (2026-09-28).
            if (users.FindById(person.Id) is { } now)
            {
                person = now;
                language = Onboarding.LanguageOf(now, update);
            }

            await ApplyAsync(result, state, person, language, botId, screen, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // The step, or what followed it, threw: the cached draft may be half-moved while the table still holds
            // the step the person was on. The table is the truth — the cache goes back to it before the boundary
            // shows the error screen, so the next message is read where the last committed step left them.
            await RollBackAsync(update.Bot, botId, state.ChatId);
            throw;
        }
    }

    /// <summary>The cache back to the table after a failed step; a reload that fails itself (the database is what failed) is logged, not thrown over the original exception.</summary>
    private async Task RollBackAsync(string bot, long botId, long chatId)
    {
        try
        {
            await drafts.ReloadAsync(bot, botId, chatId, CancellationToken.None);
        }
#pragma warning disable CA1031 // The original exception is the one the boundary must see; this one only says the rollback could not be done.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogRollbackFailed(logger, bot, chatId, exception);
        }
    }

    /// <summary>What a step decided, carried out.</summary>
    private async Task ApplyAsync(
        StepResult result,
        DraftState state,
        UserInfo person,
        string language,
        long botId,
        Screen current,
        CancellationToken cancellationToken)
    {
        switch (result.Outcome)
        {
            case StepOutcome.Stay when result.Changed && flows.FindStep(state.FlowCode, state.StepCode) is { } same:
                await RedrawAsync(same, state, person, language, botId, result.Hint, cancellationToken);
                return;

            case StepOutcome.Stay:
                await ShowAsync(state, current with { Hint = result.Hint }, language, botId, cancellationToken);
                return;

            case StepOutcome.Next when result.Step is { } next:
                if (result.FromTheTop)
                {
                    state.Stack.Clear();
                }
                else if (result.From is { } from)
                {
                    CutBackTo(state, from);
                }
                else
                {
                    Walk(state, next);
                }

                state.StepCode = next;

                // A step that moves on may say what it did — «✅ Збережено» over the card it returns to.
                await EnterAsync(state, person, language, botId, hint: result.Hint, cancellationToken);
                return;

            case StepOutcome.Back:
                await BackAsync(state, person, language, botId, cancellationToken);
                return;

            case StepOutcome.Menu:
                await LeaveAsync(state, person, language, botId, cancellationToken);
                return;

            case StepOutcome.Finish:
                await FinishAsync(result.Result, state, person, language, botId, cancellationToken);
                return;

            case StepOutcome.Start when result.Step is { } other:
                await HandOverAsync(other, result, state, person, language, botId, current, cancellationToken);
                return;

            default:
                await ShowAsync(state, current, language, botId, cancellationToken);
                return;
        }
    }

    /// <summary>
    /// One flow hands the person to another (part 17). The draft that was open is replaced rather than suspended:
    /// the screen that offered this was a list of things to do, not a sentence half-said, and coming back to it
    /// afterwards would be coming back to a list that has since changed. A person who may not start the other flow
    /// is told so and stays where they are — the offer was a convenience, never the permission (SECURITY §3).
    /// </summary>
    private async Task HandOverAsync(
        string flowCode,
        StepResult result,
        DraftState state,
        UserInfo person,
        string language,
        long botId,
        Screen current,
        CancellationToken cancellationToken)
    {
        StartOutcome outcome = await StartFlowAsync(
            state.Bot,
            state.ChatId,
            person,
            new Abstractions.Reminders.FlowStart(flowCode, result.ObjectId, result.Values),
            replaceDraft: true,
            cancellationToken: cancellationToken);

        if (outcome != StartOutcome.Started)
        {
            await ShowAsync(state, current with { Hint = texts.Resolve("flow.cannot_start", language) }, language, botId, cancellationToken);
        }
    }

    /// <summary>
    /// The same step again, drawn from what is true now rather than repeated. A step asks for this when its handler
    /// changed what the screen says — ↩️ on a list of today's records is the first of them (part 14).
    /// </summary>
    private async Task RedrawAsync(IStep step, DraftState state, UserInfo person, string language, long botId, string? hint, CancellationToken cancellationToken)
    {
        FlowContext context = Context(state, person, language);
        Screen screen = await step.RenderAsync(context, cancellationToken);
        state.Question = Remember(context, state.Question);
        await ShowAsync(state, screen with { Hint = hint }, language, botId, cancellationToken);
    }

    /// <summary>
    /// Arrives at a step and shows it — after giving the step the chance to decide it has nothing to ask. That is how
    /// a foreman with one object never sees the object picker: the step answers itself and the flow moves on.
    /// </summary>
    private async Task EnterAsync(
        DraftState state,
        UserInfo person,
        string language,
        long botId,
        string? hint,
        CancellationToken cancellationToken,
        bool backwards = false)
    {
        for (int hop = 0; hop < MaximumAutomaticSteps; hop++)
        {
            if (flows.FindStep(state.FlowCode, state.StepCode) is not { } step)
            {
                await drafts.ClearAsync(botId, state.ChatId, cancellationToken);
                await SendAsync(state.Bot, state.ChatId, Menu(state.Bot, person, language) with { Hint = texts.Resolve("draft.gone", language) }, language, null, cancellationToken);
                return;
            }

            FlowContext context = Context(state, person, language, returning: backwards);
            StepResult? entered = await step.EnterAsync(context, cancellationToken);
            if (entered is null)
            {
                Screen screen = await step.RenderAsync(context, cancellationToken);
                state.Question = Remember(context, state.Question);
                await ShowAsync(state, hint is null ? screen : screen with { Hint = hint }, language, botId, cancellationToken);
                return;
            }

            switch (entered.Outcome)
            {
                case StepOutcome.Next when backwards:
                    // ◀️ landed on a step that answers itself — the object picker of a foreman with one object. It
                    // has nothing to show, so going back keeps going back rather than bouncing forward off it.
                    if (state.Stack.Count == 0)
                    {
                        await LeaveAsync(state, person, language, botId, cancellationToken);
                        return;
                    }

                    state.StepCode = state.Stack[^1];
                    state.Stack.RemoveAt(state.Stack.Count - 1);
                    continue;

                case StepOutcome.Next when entered.Step is { } next:
                    Walk(state, next);
                    state.StepCode = next;
                    continue;

                case StepOutcome.Finish:
                    await FinishAsync(entered.Result, state, person, language, botId, cancellationToken);
                    return;

                default:
                    await LeaveAsync(state, person, language, botId, cancellationToken);
                    return;
            }
        }

        LogStepLoop(logger, state.FlowCode, state.StepCode);
        await LeaveAsync(state, person, language, botId, cancellationToken);
    }

    /// <summary>One step back, keeping what has been filled in; from the first step it leaves the flow.</summary>
    private async Task BackAsync(DraftState state, UserInfo person, string language, long botId, CancellationToken cancellationToken)
    {
        if (state.Stack.Count == 0)
        {
            await LeaveAsync(state, person, language, botId, cancellationToken);
            return;
        }

        state.StepCode = state.Stack[^1];
        state.Stack.RemoveAt(state.Stack.Count - 1);
        state.Question = null;
        await EnterAsync(state, person, language, botId, hint: null, cancellationToken, backwards: true);
    }

    /// <summary>
    /// Records the step being left as the one ◀️ returns to — unless the step being gone to is already on the path,
    /// in which case the path is cut back to it: a screen is one place, and coming to it from a screen it opened is
    /// coming back. The card that opened its rename screen is returned to, not visited a second time, so ◀️ from
    /// the card is the list it came from rather than the rename screen again.
    /// </summary>
    private static void Walk(DraftState state, string next)
    {
        int visited = state.Stack.LastIndexOf(next);
        if (visited >= 0)
        {
            state.Stack.RemoveRange(visited, state.Stack.Count - visited);
            return;
        }

        state.Stack.Add(state.StepCode);
    }

    /// <summary>The path is cut back to this step, which becomes what ◀️ returns to — see <see cref="StepResult.From"/>.</summary>
    private static void CutBackTo(DraftState state, string from)
    {
        int visited = state.Stack.LastIndexOf(from);
        if (visited >= 0)
        {
            state.Stack.RemoveRange(visited + 1, state.Stack.Count - visited - 1);
            return;
        }

        state.Stack.Clear();
        state.Stack.Add(from);
    }

    /// <summary>The person left: the draft goes, and the note says what was discarded so nothing disappears silently.</summary>
    private async Task LeaveAsync(DraftState state, UserInfo person, string language, long botId, CancellationToken cancellationToken)
    {
        await drafts.ClearAsync(botId, state.ChatId, cancellationToken);
        string what = flows.Find(state.FlowCode) is { } flow ? texts.Resolve(flow.MenuKey, language) : state.FlowCode;
        Screen leaving = Menu(state.Bot, person, language) with { Hint = texts.Resolve("draft.discarded", language, what) };
        await SendAsync(state.Bot, state.ChatId, leaving, language, null, cancellationToken);
    }

    /// <summary>The flow is done: the result replaces the card that is on screen, and the menu follows.</summary>
    private async Task FinishAsync(FlowResult? result, DraftState state, UserInfo person, string language, long botId, CancellationToken cancellationToken)
    {
        int? card = state.ScreenMessageId;
        ObjectInfo? site = state.Draft.ObjectId is { } id ? objects.FindById(id) : null;
        SuspendedConversation? suspended = SuspendedConversation.Parse(state.Draft.Get<string>(SuspendedConversation.Key));
        await drafts.ClearAsync(botId, state.ChatId, cancellationToken);

        if (result is not null)
        {
            await SendAsync(state.Bot, state.ChatId, Screens.Result(result, state.ModuleCode, site), language, card, cancellationToken);
        }

        // The flow that was interrupted comes back exactly where it was, with a line that says so (UI_KIT §4).
        if (suspended is not null && flows.FindStep(suspended.FlowCode, suspended.StepCode) is { } step)
        {
            DraftState restored = suspended.Restore(state.Bot, state.ChatId, person.Id);
            Screen screen = await step.RenderAsync(Context(restored, person, language), cancellationToken);
            await ShowAsync(restored, screen with { Hint = texts.Resolve("draft.resumed", language) }, language, botId, cancellationToken);
            return;
        }

        await SendAsync(state.Bot, state.ChatId, Menu(state.Bot, person, language), language, null, cancellationToken);
    }

    /// <summary>Saves the draft and puts the screen on the person's phone — in that order, so a crash costs nothing.</summary>
    private async Task ShowAsync(DraftState state, Screen screen, string language, long botId, CancellationToken cancellationToken)
    {
        await drafts.SaveAsync(state, botId, Idle(state.UserId), cancellationToken);
        int? before = state.ScreenMessageId;
        state.ScreenMessageId = await SendAsync(state.Bot, state.ChatId, screen, language, state.ScreenMessageId, cancellationToken, state);

        // The second write exists only to remember which message the next screen may edit. On an ordinary keyboard
        // screen there is no such message and nothing has changed, so the common update costs one write, not two.
        if (state.ScreenMessageId != before)
        {
            await drafts.SaveAsync(state, botId, Idle(state.UserId), cancellationToken);
        }
    }

    /// <summary>
    /// Sends a screen, editing the message that is already on the phone when the screen answers it — that is how a
    /// confirmation card becomes the record instead of being followed by one (UI_KIT §4 <c>ResultMessage</c>).
    /// Returns the message id to edit next time, or <see langword="null"/> when there is nothing left to edit.
    /// <para>
    /// Telegram carries one keyboard per message, and the transport refuses a message with both. A screen with buttons
    /// under it <i>and</i> a bottom keyboard of its own is therefore two messages: the keyboard first, on its breadcrumb
    /// line, and then the card — but the keyboard only when the phone does not have that one already, which
    /// <paramref name="state"/> remembers. So a form redrawn after each press stays one message, edited in place, and
    /// its ◀️ Назад · 🏠 Меню stay on the phone underneath (2026-09-28; until then the office queue and the admin's
    /// status screen, which have both, were refused by the transport, as Telegram would refuse them, and only the fake
    /// transport of the tests sent them).
    /// </para>
    /// </summary>
    private async Task<int?> SendAsync(
        string bot,
        long chatId,
        Screen screen,
        string language,
        int? editMessageId,
        CancellationToken cancellationToken,
        DraftState? state = null)
    {
        OutgoingMessage message = renderer.Render(screen, language);

        // A Mini App page opened from the bottom keyboard gets no init data from Telegram; the address carries who
        // it was sent to instead (plan/20 §4 revision 2026-10-06). A private chat's id is the person's account.
        message = message with { ReplyKeyboard = tickets.Stamp(message.ReplyKeyboard, bot, chatId) };
        if (message.ReplyKeyboard is { } keyboard && message.InlineKeyboard is not null)
        {
            message = message with { ReplyKeyboard = null };
            if (state?.Keyboard != keyboard.Signature)
            {
                SendResult carried = await sender.SendNowAsync(bot, chatId, ScreenRenderer.KeyboardCarrier(screen, keyboard), cancellationToken);
                OnPhone(state, carried.IsSent ? keyboard : null);

                // The card that could have been edited is above the keyboard's line now; the new one goes below it.
                editMessageId = null;
            }
        }

        if (editMessageId is { } id && !screen.Fresh && message.ReplyKeyboard is null)
        {
            SendResult edited = await sender.EditAsync(bot, chatId, id, message, cancellationToken);
            if (edited.IsSent)
            {
                return screen.Inline.Count > 0 ? id : null;
            }
        }

        SendResult sent = await sender.SendNowAsync(bot, chatId, message, cancellationToken);
        if (sent.IsSent && message.ReplyKeyboard is { } shown)
        {
            OnPhone(state, shown);
        }

        return screen.Inline.Count > 0 ? sent.MessageId : null;

        static void OnPhone(DraftState? state, ReplyKeyboard? keyboard)
        {
            if (state is not null)
            {
                state.Keyboard = keyboard?.Signature;
            }
        }
    }

    private FlowContext Context(DraftState state, UserInfo person, string language, bool returning = false) =>
        new(state.Bot, state.ChatId, person, language, state.Draft, settings, objects, texts, clock) { Returning = returning };

    /// <summary>The question the step left behind, if any; otherwise whatever was already waiting.</summary>
    private PendingQuestion? Remember(FlowContext context, PendingQuestion? existing) =>
        context.Asked is { } asked
            ? new PendingQuestion(asked.Question, asked.ReturnStep, clock.UtcNow)
            : existing;

    /// <summary>How long this person's drafts live before the sweeper discards them.</summary>
    private TimeSpan Idle(long? userId)
    {
        int minutes = settings.Resolve<int>(IdleSetting, userId);
        return TimeSpan.FromMinutes(minutes > 0 ? minutes : 30);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "A draft points at the step {StepCode} of the flow {FlowCode}, which this version does not have")]
    private static partial void LogUnknownStep(ILogger logger, string flowCode, string stepCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Bot}: the draft of chat {ChatId} could not be rolled back to the table after a failed step")]
    private static partial void LogRollbackFailed(ILogger logger, string bot, long chatId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The step {StepCode} of {FlowCode} made the draft too big; the answer was refused")]
    private static partial void LogDraftTooBig(ILogger logger, string flowCode, string stepCode);

    [LoggerMessage(Level = LogLevel.Error, Message = "The flow {FlowCode} kept passing itself on from {StepCode}; the conversation was returned to the menu")]
    private static partial void LogStepLoop(ILogger logger, string flowCode, string stepCode);
}
