using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Staffing.Application.Abstractions;
using IBK.Bots.Staffing.Infrastructure.Callbacks;

namespace IBK.Bots.Staffing.Infrastructure.Flows;

/// <summary>
/// "What did I send today?" for this module (NOTIFICATIONS §2, plan/14 §4): every report of the day in the
/// platform's states — written ✅, replaced by a later one ✅ (it is still done, only not the one that counts),
/// taken back ↩️ — with ↩️ offered while the window is open. The daily summary and «📋 Мої записи» read the
/// same list, so they can never disagree.
/// </summary>
internal sealed class StaffingStatusProvider(ReportService reports, IUserDirectory users, ITexts texts) : IProcessingStatusProvider
{
    public string ModuleCode => ModuleCodes.Staffing;

    public async Task<IReadOnlyList<ProcessingItem>> TodayAsync(long userId, DateOnly day, string language, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<StaffingReport> today = await reports.OfDayAsync(userId, day, cancellationToken);
        UserInfo? person = users.FindById(userId);
        List<ProcessingItem> items = new(today.Count);

        foreach (StaffingReport report in today)
        {
            string state = report.Status switch
            {
                ReportStatuses.Cancelled => ProcessingStates.Cancelled,
                _ => ProcessingStates.Done,
            };

            IReadOnlyList<ScreenButton>? actions = person is not null && reports.CanUndo(report, person)
                ? [new ScreenButton(texts.Resolve("staffing.btn.undo", language), StaffingCallbacks.Undo(report.Id))]
                : null;

            items.Add(new ProcessingItem(
                "report",
                report.Id,
                state,
                reports.Cards.Line(report, reports.ObjectName(report.ObjectId), language),
                report.CancelledAt ?? report.SubmittedAt,
                actions));
        }

        return items;
    }
}
