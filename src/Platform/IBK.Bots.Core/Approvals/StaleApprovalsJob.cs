using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data.Approvals;
using IBK.Bots.Core.Incidents;
using IBK.Bots.Core.Jobs;
using IBK.Bots.Core.Localization;

namespace IBK.Bots.Core.Approvals;

/// <summary>
/// One 🟡 line a day about what nobody has decided (plan/25 §4, NOTIFICATIONS §7). It expires nothing and chases
/// nobody privately: an approval left for two days is usually a person who is away, and the answer to that is for
/// somebody to see the list — not for the bot to start prodding people, which is how a bot gets muted.
/// </summary>
public sealed class StaleApprovalsJob(
    ApprovalStore store,
    IMonitoringGroup monitoring,
    IUserDirectory users,
    ITexts texts,
    ISettings settings,
    IClock clock) : IJobHandler
{
    public const string PatienceSetting = "approvals.stale_hours";

    /// <summary>What is used when the setting is missing or nonsense; a day is the shortest useful patience.</summary>
    public const int DefaultPatienceHours = 24;

    /// <summary>Beyond this many the message says "and N more" instead of scrolling for a minute.</summary>
    public const int MaximumLines = 15;

    public string Kind => JobKinds.ApprovalsStale;

    public async Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        int hours = settings.Resolve<int>(PatienceSetting);
        TimeSpan patience = TimeSpan.FromHours(hours > 0 ? hours : DefaultPatienceHours);

        IReadOnlyList<Approval> stale = await store.StaleAsync(patience, clock.UtcNow, cancellationToken);
        if (stale.Count == 0)
        {
            return;
        }

        string language = Languages.Default;
        List<string> lines = [texts.Resolve("approval.stale.title", language, stale.Count.ToString(CultureInfo.InvariantCulture))];
        lines.AddRange(stale.Take(MaximumLines).Select(approval => Line(approval, language)));
        if (stale.Count > MaximumLines)
        {
            lines.Add(texts.Resolve("approval.stale.more", language, (stale.Count - MaximumLines).ToString(CultureInfo.InvariantCulture)));
        }

        await monitoring.PostAsync(string.Join("\n", lines), cancellationToken);
    }

    /// <summary>One waiting decision, as somebody reading the group at nine in the morning needs it: what and since when.</summary>
    private string Line(Approval approval, string language) =>
        texts.Resolve(
            "approval.stale.line",
            language,
            approval.Kind,
            approval.Id,
            Formats.Day(DateOnly.FromDateTime(Formats.Local(approval.CreatedAt).DateTime)),
            users.FindById(approval.RequestedBy)?.FullName ?? string.Empty,
            approval.AssignedRole);
}
