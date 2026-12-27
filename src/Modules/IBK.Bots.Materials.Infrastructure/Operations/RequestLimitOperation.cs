using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Ui;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Flows;

namespace IBK.Bots.Materials.Infrastructure.Operations;

/// <summary>
/// «💰 Ліміт заявки» (plan/15 §12, decided by the owner 2026-10-07): the most one request on an object may come to
/// at the sheet's prices, set by the estimator or an administrator. A request over it is marked on the estimator's
/// card; the foreman is not told. The office's menu and the administrator's both find it through the operations
/// registry.
/// </summary>
internal sealed class RequestLimitOperation(RequestService requests, ISettingsAdministration settings, IUserModuleState state) : IModuleOperation
{
    public const string OperationCode = "materials.request_limit";

    public string Code => OperationCode;

    public string ModuleCode => ModuleCodes.Materials;

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Admin];

    public string CaptionKey => "materials.op.request_limit";

    public IFlow Flow { get; } = new RequestLimitFlow(requests, settings, state);
}

/// <summary>Object → the sum, or «♾ Без ліміту».</summary>
internal sealed class RequestLimitFlow(RequestService requests, ISettingsAdministration settings, IUserModuleState state) : IFlow
{
    public const string FlowCode = "materials.request_limit";

    public const string ObjectStepCode = "object";

    public const string SumStepCode = "sum";

    public string Code => FlowCode;

    public string ModuleCode => ModuleCodes.Materials;

    public string MenuKey => "materials.op.request_limit";

    public IReadOnlyList<IStep> Steps { get; } =
    [
        new ObjectStep(ObjectStepCode, ModuleCodes.Materials, SumStepCode, state),
        new RequestLimitStep(requests, settings),
    ];
}

/// <summary>
/// What the limit is now, and the new one: a sum in hryvnias as a person writes it («50000», «12 500,50», «50 000 грн»)
/// or «♾ Без ліміту», which writes <c>0</c> for this object — so a global limit set later does not reach an object the
/// estimator freed on purpose. Written through the settings administration, so the audit log keeps who changed it.
/// </summary>
internal sealed record RequestLimitStep(RequestService Requests, ISettingsAdministration Settings)
    : UiStep(RequestLimitFlow.SumStepCode, "materials.limit.title", null)
{
    /// <summary>The largest limit, in hryvnias — the same ceiling as a price.</summary>
    public const decimal MaximumHryvnias = 100_000_000m;

    private const string NoneAction = "none";

    public override StepInput Accepts => StepInput.Text;

    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        long objectId = context.Draft.ObjectId ?? 0;
        return Task.FromResult(new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text("materials.limit.what", Requests.ObjectName(objectId), Shown(context, Requests.Limit(objectId))),
            context.Text("materials.limit.next"))
        {
            Keyboard = ScreenKeyboard.Pairs([context.Option(NoneAction, "materials.limit.none.btn")]),
        });
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        long limit;
        if (input.IsButton(NoneAction))
        {
            limit = 0;
        }
        else if (!TryHryvnias(input.Text, out limit))
        {
            return StepResult.Stay(context.Text("materials.limit.hint", Formats.Money((long)(MaximumHryvnias * 100m), context.Language)));
        }

        long objectId = context.Draft.ObjectId ?? 0;
        Result written = await Settings.SetOverrideAsync(
            RequestService.LimitSetting,
            SettingScopes.ObjectScope,
            objectId,
            limit.ToString(CultureInfo.InvariantCulture),
            context.User.Id,
            cancellationToken);
        if (!written.IsSuccess)
        {
            return StepResult.Finish(new FlowResult(ProcessingStates.Failed, context.Text("materials.limit.failed")));
        }

        return StepResult.Finish(new FlowResult(
            ProcessingStates.Done,
            context.Text("materials.limit.done", Requests.ObjectName(objectId), Shown(context, limit)),
            context.Text("materials.limit.done.next")));
    }

    /// <summary>A sum in hryvnias, as kopecks: more than nothing and not over the ceiling; «грн» and «₴» may stand beside it.</summary>
    internal static bool TryHryvnias(string? written, out long kopecks)
    {
        kopecks = 0;
        if (string.IsNullOrWhiteSpace(written))
        {
            return false;
        }

        string digits = new string([.. written.Where(static ch => !char.IsLetter(ch) && ch != '₴')]).Trim().TrimEnd('.');
        if (ResourceSheet.Number(digits) is not { } value || value <= 0 || value > MaximumHryvnias)
        {
            return false;
        }

        kopecks = (long)Math.Round(value * 100m, MidpointRounding.AwayFromZero);
        return kopecks > 0;
    }

    private static string Shown(FlowContext context, long limit) =>
        limit > 0 ? Formats.Money(limit, context.Language) : context.Text("materials.limit.none");
}
