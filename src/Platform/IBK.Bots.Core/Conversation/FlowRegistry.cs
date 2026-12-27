using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;

namespace IBK.Bots.Core.Conversation;

/// <summary>
/// Which flows this bot offers (plan/08 §5). Built once while the host is composed, from the flows the registered
/// modules contribute; after that it is read-only, so finding a step is two dictionary hits on the hot path.
/// Two flows with the same code, or a flow with two steps of the same code, stop the process at startup for the same
/// reason two handlers of one callback prefix do: a conversation that could go to either of two places is a bug that
/// shows up as data written in the wrong module, months later.
/// </summary>
public sealed class FlowRegistry
{
    private readonly Dictionary<string, IFlow> _flows = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Flow, string Step), IStep> _steps = [];

    public FlowRegistry(IEnumerable<IFlow> flows)
    {
        ArgumentNullException.ThrowIfNull(flows);

        foreach (IFlow flow in flows)
        {
            if (!ModuleCodes.IsKnown(flow.ModuleCode))
            {
                throw new InvalidOperationException(
                    $"The flow \"{flow.Code}\" belongs to module \"{flow.ModuleCode}\", which is not one of ModuleCodes.All.");
            }

            if (!_flows.TryAdd(flow.Code, flow))
            {
                throw new InvalidOperationException($"Two flows are registered under the code \"{flow.Code}\".");
            }

            if (flow.Steps.Count == 0)
            {
                throw new InvalidOperationException($"The flow \"{flow.Code}\" has no steps; its first step is its entry.");
            }

            foreach (IStep step in flow.Steps)
            {
                if (!_steps.TryAdd((flow.Code, step.Code), step))
                {
                    throw new InvalidOperationException($"The flow \"{flow.Code}\" has two steps called \"{step.Code}\".");
                }
            }
        }
    }

    /// <summary>The flows, in registration order — the order of the main menu.</summary>
    public IReadOnlyList<IFlow> All => [.. _flows.Values];

    public IFlow? Find(string? code) => code is null ? null : _flows.GetValueOrDefault(code);

    public IStep? FindStep(string flow, string step) => _steps.GetValueOrDefault((flow, step));

    /// <summary>The first step of a flow — where it starts and where <c>◀️ Назад</c> stops.</summary>
    public IStep? Entry(string flow) => Find(flow)?.Steps[0];
}
