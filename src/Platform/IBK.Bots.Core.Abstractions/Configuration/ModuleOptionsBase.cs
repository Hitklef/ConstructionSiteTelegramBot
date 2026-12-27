namespace IBK.Bots.Core.Abstractions.Configuration;

/// <summary>
/// Base of a module's developer settings, bound from <c>Modules:&lt;Code&gt;</c> by the module itself
/// (<c>services.AddModuleOptions&lt;ExpensesOptions&gt;("Expenses")</c>). Runtime policies an admin may change live in
/// <c>core.settings</c> (part 05), not here.
/// </summary>
public abstract class ModuleOptionsBase
{
    /// <summary>
    /// Reserved for a module's own developer settings. Nothing reads it today: which modules a bot exposes is the
    /// bot's module list (<c>Bots:Instances:&lt;name&gt;:Modules</c>), and a module built in but listed by no bot is
    /// unreachable — the Host says so at start (until 2026-10-02 this summary and <c>.env.example</c> promised a
    /// switch nothing implemented).
    /// </summary>
    public bool Enabled { get; set; } = true;
}
