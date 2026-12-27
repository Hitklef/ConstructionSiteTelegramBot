using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;

namespace IBK.Bots.Core.Conversation;

/// <summary>
/// Whether a flow shows its confirmation card at all (UI_KIT §4 <c>PolicyGate</c>, plan/08 §4). The decision belongs
/// to an admin, not to a module: <c>confirm.&lt;flow&gt;</c> is a scoped setting, so it can be switched off for one
/// trusted foreman, for one object where every entry is checked anyway, or globally — and it resolves
/// person → object → global like every other policy.
/// When it is off the flow does not silently skip a screen: the person is told that this is how it was configured,
/// so a missing confirmation never reads like a bug.
/// </summary>
public sealed class PolicyGate(ISettings settings)
{
    /// <summary>The setting that decides whether a flow is confirmed: <c>confirm.expense_text</c> and its siblings.</summary>
    public static string SettingFor(string flowCode) => "confirm." + flowCode;

    /// <summary>Whether this person, on this object, has to confirm this flow before it is written.</summary>
    public bool Confirms(string flowCode, long userId, long? objectId)
    {
        SettingDescriptor? descriptor = settings.Describe(SettingFor(flowCode));

        // A flow whose policy nobody declared is always confirmed: the safe answer to "we do not know" is to ask.
        return descriptor is null || settings.Resolve<bool>(SettingFor(flowCode), userId, objectId);
    }

    /// <summary>
    /// Runs the confirmation step or skips it. Skipping returns the result the step would have produced on ✅ and the
    /// sentence that explains why nothing was asked.
    /// </summary>
    public async Task<FlowResult?> SkipAsync(
        string flowCode,
        FlowContext context,
        Func<FlowContext, CancellationToken, Task<FlowResult>> complete,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(complete);

        if (Confirms(flowCode, context.User.Id, context.Draft.ObjectId))
        {
            return null;
        }

        FlowResult result = await complete(context, cancellationToken);
        return result with { Next = context.Text("confirm.skipped") };
    }
}
