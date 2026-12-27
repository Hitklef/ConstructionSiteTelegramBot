using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Core.Jobs;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Conversation;

/// <summary>
/// There is no session to close, so something has to notice that a conversation stopped (plan/08 §4). Once a minute
/// this walks the open drafts and does two things, both of them small and both of them about not leaving a person
/// wondering:
/// <list type="bullet">
/// <item>a draft nobody has touched for <c>draft.idle_minutes</c> is discarded, with one line that names what was
/// discarded and the main menu under it — silently losing what somebody half-filled in is how a bot loses trust;</item>
/// <item>a question that has been waiting for <c>clarification.reminder_minutes</c> is asked once more, and only
/// once, because a second reminder is nagging and a third is noise.</item>
/// </list>
/// </summary>
public sealed partial class IdleSweeper(
    DraftStore drafts,
    FlowRegistry flows,
    ConversationEngine engine,
    IBotSender sender,
    ScreenRenderer renderer,
    BotRegistry bots,
    IUserDirectory users,
    ISettings settings,
    ITexts texts,
    IClock clock,
    ILogger<IdleSweeper> logger) : IJobHandler
{
    public const string ReminderSetting = "clarification.reminder_minutes";

    public string Kind => JobKinds.DraftIdleSweep;

    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        // The first tick after the migrations is where the open conversations come back into memory: the scheduler
        // already waits for the database, so there is no second place that has to know when that happened.
        if (!drafts.IsLoaded)
        {
            await drafts.LoadAsync(bots.Find, cancellationToken);
        }

        DateTimeOffset now = clock.UtcNow;
        int expired = 0;
        int reminded = 0;

        foreach (DraftState state in drafts.Snapshot())
        {
            if (now >= state.ExpiresAt)
            {
                await ExpireAsync(state, cancellationToken);
                expired++;
                continue;
            }

            if (await RemindAsync(state, now, cancellationToken))
            {
                reminded++;
            }
        }

        if (expired > 0 || reminded > 0)
        {
            LogSwept(logger, expired, reminded);
        }
    }

    /// <summary>The draft is gone; the person is told what it was and is back in the menu.</summary>
    private async Task ExpireAsync(DraftState state, CancellationToken cancellationToken)
    {
        UserInfo? person = state.UserId is { } id ? users.FindById(id) : null;
        string language = person?.Language ?? Languages.Default;
        string what = flows.Find(state.FlowCode) is { } flow ? texts.Resolve(flow.MenuKey, language) : state.FlowCode;

        await drafts.ClearAsync(bots.Require(state.Bot), state.ChatId, cancellationToken);
        Screen menu = engine.Menu(state.Bot, person, language) with { Hint = texts.Resolve("draft.expired", language, what) };
        await sender.SendNowAsync(state.Bot, state.ChatId, renderer.Render(menu, language), cancellationToken);
    }

    /// <summary>Asks the waiting question one more time. <see langword="false"/> when there is nothing to ask.</summary>
    private async Task<bool> RemindAsync(DraftState state, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (state.Question is not { Reminded: false } question)
        {
            return false;
        }

        int minutes = settings.Resolve<int>(ReminderSetting, state.UserId);
        TimeSpan wait = TimeSpan.FromMinutes(minutes > 0 ? minutes : 10);
        if (now - question.AskedAt < wait)
        {
            return false;
        }

        UserInfo? person = state.UserId is { } id ? users.FindById(id) : null;
        string language = person?.Language ?? Languages.Default;
        Screen reminder = new(string.Empty, question.Question, texts.Resolve("clarification.reminder", language));
        await sender.SendNowAsync(state.Bot, state.ChatId, renderer.Render(reminder, language), cancellationToken);

        state.Question = question with { Reminded = true };
        await drafts.SaveAsync(state, bots.Require(state.Bot), state.ExpiresAt - now, cancellationToken);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Drafts: {Expired} discarded, {Reminded} question(s) asked again")]
    private static partial void LogSwept(ILogger logger, int expired, int reminded);
}
