using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;

namespace IBK.Bots.Testing;

/// <summary>
/// A status provider the test drives: it says what state a subject is in, and remembers being asked. It stands in
/// for what every real module owes the platform — the one place that knows where somebody's submission has got to.
/// </summary>
public sealed class TestStatusProvider(string moduleCode = ModuleCodes.Expenses) : IProcessingStatusProvider
{
    private readonly Dictionary<(string Type, long Id), ProcessingItem> _items = [];
    private readonly Lock _gate = new();

    public string ModuleCode => moduleCode;

    /// <summary>How many times the platform asked; the progress notice must ask before it speaks.</summary>
    public int Asked { get; private set; }

    /// <summary>Puts a subject into a state, as a module would when its own work moved on.</summary>
    public void Set(string subjectType, long subjectId, string state, string summary, DateTimeOffset at)
    {
        lock (_gate)
        {
            _items[(subjectType, subjectId)] = new ProcessingItem(subjectType, subjectId, state, summary, at);
        }
    }

    public Task<IReadOnlyList<ProcessingItem>> TodayAsync(long userId, DateOnly day, string language, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            Asked++;
            return Task.FromResult<IReadOnlyList<ProcessingItem>>([.. _items.Values]);
        }
    }
}
