using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Notifications;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Notifications;
using IBK.Bots.Staffing.Infrastructure.Flows;

namespace IBK.Bots.Staffing.Infrastructure.Callbacks;

/// <summary>
/// ↩️ under a submitted timesheet (the <c>st</c> prefix, UI_KIT §3). The handler decides nothing: it resolves the
/// person, hands the id to the service, and the service re-reads the row and checks whose it is before anything
/// happens (SECURITY §3). When the cancellation goes through, the card the person pressed becomes the record of it.
/// </summary>
internal sealed class StaffingCallbackHandler(
    ReportService reports,
    IBotSender sender,
    ScreenRenderer renderer,
    StatusMessageRenderer statuses,
    IUserDirectory users,
    ITexts texts) : ICallbackHandler
{
    public string Prefix => StaffingCallbacks.Prefix;

    public async Task<string?> HandleAsync(CallbackData data, IncomingUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(update);

        UserInfo? person = users.FindByTelegramUserId(update.TelegramUserId);
        string language = Onboarding.LanguageOf(person, update);
        if (person is null || !person.CanWork || data.Action != StaffingCallbacks.UndoAction)
        {
            return texts.Resolve("callback.expired", language);
        }

        (string toast, FlowResult? card) = await reports.CancelAsync(data.Id, person, cancellationToken);
        if (card is not null && update.Callback?.MessageId is { } message and > 0)
        {
            Screen screen = statuses.Result(
                new NotifySubject(ModuleCodes.Staffing, "report", data.Id, person.Id),
                card,
                person.Language);
            await sender.EditAsync(update.Bot, update.ChatId, message, renderer.Render(screen, person.Language), cancellationToken);
        }

        return toast;
    }
}
