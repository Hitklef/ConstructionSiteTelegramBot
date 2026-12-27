using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Expenses.Application.Abstractions;
using IBK.Bots.Expenses.Infrastructure.Callbacks;
using IBK.Bots.Expenses.Infrastructure.Flows;

namespace IBK.Bots.Expenses.Infrastructure.Submissions;

/// <summary>
/// "What did I send today?" for this module (NOTIFICATIONS §2, plan/13 §4): every submission of the day as one item
/// in the platform's nine states — received ⏳, processing 🔄, needs confirmation ❓, written ✅, cancelled ↩️,
/// failed or unrecognised ⚠️ — with ↩️ while a written one is still inside the cancel window. The daily summary and
/// the "my records" screen read the same list.
/// </summary>
internal sealed class ExpensesStatusProvider(SubmissionService submissions, IObjectDirectory objects, IUserDirectory users, ITexts texts) : IProcessingStatusProvider
{
    public string ModuleCode => ModuleCodes.Expenses;

    public async Task<IReadOnlyList<ProcessingItem>> TodayAsync(long userId, DateOnly day, string language, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<(Submission Submission, IReadOnlyList<ExpenseRecord> Records)> today = await submissions.TodayAsync(userId, day, cancellationToken);
        UserInfo? person = users.FindById(userId);
        List<ProcessingItem> items = new(today.Count);

        foreach ((Submission submission, IReadOnlyList<ExpenseRecord> records) in today)
        {
            IReadOnlyList<ExpenseRecord> written = [.. records.Where(static record => record.IsWritten)];
            string state = written.Count > 0
                ? ProcessingStates.Done
                : records.Count > 0 ? ProcessingStates.Cancelled : RecordsStep.State(submission.Status);
            string objectName = objects.FindById(submission.ObjectId)?.Name ?? string.Empty;
            IReadOnlyList<ScreenButton>? actions = written.Count > 0 && person is not null && submissions.CanUndo(person, submission.ObjectId, written)
                ? [new ScreenButton(texts.Resolve("expenses.btn.undo", language), ExpensesCallbacks.Undo(submission.Id))]
                : null;

            items.Add(new ProcessingItem(
                "submission",
                submission.Id,
                state,
                submissions.Cards.Summary(submission, written.Count > 0 ? written : records, objectName, language),
                written.Count > 0 ? written[0].WrittenAt : submission.FinishedAt ?? submission.ReceivedAt,
                actions));
        }

        return items;
    }
}
