using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;

namespace IBK.Bots.Core.Modules;

/// <summary>
/// The actions one module offers another module's screen (plan/09 §5, plan/17 §4). It exists so that the office
/// module can render "позначити замовленим" without knowing that the materials module exists: it asks here what a
/// person of its role may start, and gets back flows it starts through the ordinary engine.
/// The authorisation is done here and again when the flow runs (SECURITY §3): a list is a convenience, never a
/// permission.
/// </summary>
public sealed class ModuleOperationsRegistry(ModuleRegistry modules)
{
    /// <summary>Every operation of every registered module, in registration order.</summary>
    public IReadOnlyList<IModuleOperation> All => modules.Operations;

    public IModuleOperation? Find(string? code) =>
        code is null ? null : All.FirstOrDefault(operation => operation.Code == code);

    /// <summary>What this person may start right now.</summary>
    public IReadOnlyList<IModuleOperation> For(UserInfo person)
    {
        ArgumentNullException.ThrowIfNull(person);

        return [.. All.Where(operation => Allows(operation, person))];
    }

    /// <summary>Whether this person may start this operation — asked again at execution time, never trusted from a button.</summary>
    public static bool Allows(IModuleOperation operation, UserInfo person)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(person);

        return operation.AllowedRoles.Count == 0 || operation.AllowedRoles.Any(person.HasRole);
    }
}
