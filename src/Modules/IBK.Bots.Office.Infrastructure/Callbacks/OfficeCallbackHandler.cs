using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Approvals;
using IBK.Bots.Core.Conversation;

namespace IBK.Bots.Office.Infrastructure.Callbacks;

/// <summary>
/// «Відкрити» on a queue entry. The check that matters is not on the payload but on the person: an approval is
/// offered to a role, so whoever presses this must hold that role right now — an id somebody kept from yesterday,
/// or forwarded to a foreman, draws nothing and leaves a line for the monitoring group (SECURITY §3).
/// </summary>
internal sealed class OfficeCallbackHandler(
    IApprovals approvals,
    IApprovalNotifier cards,
    IUserDirectory users,
    IIncidentService incidents,
    ITexts texts) : ICallbackHandler
{
    public string Prefix => OfficeCallbacks.Prefix;

    public async Task<string?> HandleAsync(CallbackData data, IncomingUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(update);

        UserInfo? person = users.FindByTelegramUserId(update.TelegramUserId);
        string language = Onboarding.LanguageOf(person, update);
        if (person is null || !person.CanWork || data.Action != OfficeCallbacks.OpenAction)
        {
            return texts.Resolve("callback.expired", language);
        }

        if (await approvals.FindAsync(data.Id, cancellationToken) is not { } approval)
        {
            return texts.Resolve("callback.expired", language);
        }

        if (!person.HasRole(approval.AssignedRole))
        {
            await incidents.RecordAsync(
                new AppError(
                    CoreEvents.CallbackRefused,
                    ErrorLevel.Notice,
                    $"approval {approval.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)} of role {approval.AssignedRole} opened by user {person.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)}"),
                new IncidentContext(
                    ModuleCodes.Office,
                    language,
                    CorrelationScope.Id ?? Guid.Empty,
                    null,
                    null,
                    person.Id,
                    approval.ObjectId,
                    approval.SubjectType,
                    approval.SubjectId),
                cancellationToken);
            return texts.Resolve("callback.expired", language);
        }

        return await cards.ShowAsync(approval, person, update.Bot, update.ChatId, cancellationToken)
            ? null
            : texts.Resolve("office.toast.gone", language);
    }
}
