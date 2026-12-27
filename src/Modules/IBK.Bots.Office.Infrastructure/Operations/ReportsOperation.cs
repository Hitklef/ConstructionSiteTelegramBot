using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Reports;

namespace IBK.Bots.Office.Infrastructure.Operations;

/// <summary>
/// 📈 Звіти on the office's sub-menu (plan/19 §7). The reports engine is Core's, not a module's, so nothing about it
/// is duplicated here: the operation is a caption, a role and the platform's own flow. Part 18 will put the same
/// flow behind ⚙️ Адмін the same way, and part 22 adds reports without touching either.
/// <para>
/// It belongs to the office rather than to Core because the operations registry is how one module's screen offers
/// another's work, and Core is not a module: an operation of Core's own would be an entry in a registry built out of
/// "what the modules brought". Whose button it is is the office's business; what it opens is Core's.
/// </para>
/// </summary>
internal sealed class ReportsOperation(ReportsFlow reports) : IModuleOperation
{
    public const string OperationCode = "office.reports";

    public string Code => OperationCode;

    public string ModuleCode => ModuleCodes.Office;

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Admin];

    public string CaptionKey => "report.menu";

    public IFlow Flow => reports;
}
