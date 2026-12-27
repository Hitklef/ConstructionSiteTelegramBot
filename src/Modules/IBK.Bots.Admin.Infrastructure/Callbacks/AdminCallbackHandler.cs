using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;

namespace IBK.Bots.Admin.Infrastructure.Callbacks;

/// <summary>
/// The panel's press. It re-checks that whoever pressed it is still an administrator, against the
/// directory rather than against the payload — a button is a suggestion, and the state it was drawn from may be
/// minutes old (SECURITY §3).
/// </summary>
internal sealed class AdminCallbackHandler(
    IUserDirectory users,
    IDraftAdministration drafts,
    IIncidentService incidents,
    ITexts texts) : ICallbackHandler
{
    public string Prefix => AdminCallbacks.Prefix;

    public async Task<string?> HandleAsync(CallbackData data, IncomingUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(update);

        UserInfo? actor = users.FindByTelegramUserId(update.TelegramUserId);
        string language = Onboarding.LanguageOf(actor, update);

        if (actor is null || !actor.CanWork || !actor.IsAdmin)
        {
            // Somebody pressing a panel button who is not an administrator is worth a line in the log: it is either
            // a forwarded message or somebody whose role was taken away mid-conversation.
            await incidents.RecordAsync(
                new AppError(CoreEvents.CallbackRefused, ErrorLevel.Notice, $"admin callback \"{data.Action}\" refused"),
                new IncidentContext(ModuleCodes.Admin, language, TelegramUserId: update.TelegramUserId, UserId: actor?.Id),
                cancellationToken);
            return texts.Resolve("callback.expired", language);
        }

        return data.Action switch
        {
            AdminCallbacks.ResetAction => await ResetAsync(data.Id, update, language, cancellationToken),
            _ => texts.Resolve("callback.expired", language),
        };
    }

    /// <summary>
    /// 🧹: let go of one person's conversation. The engine's own reset is what does it — the same call the idle
    /// sweeper makes — so a draft cleared from here behaves exactly like one that timed out.
    /// </summary>
    private async Task<string?> ResetAsync(long userId, IncomingUpdate update, string language, CancellationToken cancellationToken)
    {
        UserInfo? person = users.All().FirstOrDefault(candidate => candidate.Id == userId);
        if (person?.TelegramUserId is not { } chatId)
        {
            return texts.Resolve("admin.status.reset.gone", language);
        }

        bool cleared = await drafts.ResetAsync(update.Bot, chatId, cancellationToken);
        await incidents.RecordAsync(
            new AppError(AdminEvents.DraftReset, ErrorLevel.Info, $"draft of user {userId} reset from the panel"),
            new IncidentContext(ModuleCodes.Admin, language, UserId: userId),
            cancellationToken);
        return texts.Resolve(cleared ? "admin.status.reset.done" : "admin.status.reset.none", language);
    }
}
