using System.Resources;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Data.DependencyInjection;
using IBK.Bots.Core.Modules;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Infrastructure.Approvals;
using IBK.Bots.Materials.Infrastructure.Callbacks;
using IBK.Bots.Materials.Infrastructure.Deliveries;
using IBK.Bots.Materials.Infrastructure.Flows;
using IBK.Bots.Materials.Infrastructure.Operations;
using IBK.Bots.Materials.Infrastructure.Persistence;
using IBK.Bots.Materials.Infrastructure.Reports;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace IBK.Bots.Materials.Infrastructure;

/// <summary>The codes this module raises (plan/06 §4); their texts live in <c>MaterialsTexts.resx</c>.</summary>
public static class MaterialsEvents
{
    /// <summary>A foreman created a request and the office was asked to decide it.</summary>
    public const string Created = "materials.created";

    /// <summary>The office approved a request, wholly or in part.</summary>
    public const string Approved = "materials.approved";

    /// <summary>The office refused a request, with a reason.</summary>
    public const string Rejected = "materials.rejected";

    /// <summary>The foreman took a request back before anybody had acted on it.</summary>
    public const string Cancelled = "materials.cancelled";

    /// <summary>A new version of an object's resource sheet was imported.</summary>
    public const string SheetImported = "materials.sheet_imported";

    /// <summary>A photographed delivery note was read and matched against what was ordered.</summary>
    public const string DeliveryRead = "materials.delivery_read";

    /// <summary>A photographed delivery note could not be read; the foreman was asked to try again.</summary>
    public const string DeliveryUnreadable = "materials.delivery_unreadable";

    /// <summary>The office refused the document; nothing of it is posted.</summary>
    public const string DeliveryRefused = "materials.delivery_refused";

    /// <summary>The office posted a delivery: this is the only event that moves a delivered quantity.</summary>
    public const string DeliveryPosted = "materials.delivery_posted";

    /// <summary>The estimator or an administrator closed a request by hand with less than was ordered (plan/15 §10).</summary>
    public const string Closed = "materials.closed";

    /// <summary>An act of completed work was uploaded; the materials report counts it from now on (plan/15 §13).</summary>
    public const string ActImported = "materials.act_imported";

    /// <summary>The estimator changed the resource sheet by hand: a position struck off, run out, put back or added (plan/15 §14).</summary>
    public const string SheetEdited = "materials.sheet_edited";

    /// <summary>A posting was taken back by the estimator (plan/16 §11): the lines count for nothing again.</summary>
    public const string DeliveryReversed = "materials.delivery_reversed";
}

/// <summary>The background work of this module (plan/10 §4, plan/16 §4).</summary>
public static class MaterialsJobs
{
    /// <summary>Reads one photographed delivery note and matches it against what was ordered (heavy).</summary>
    public const string RecognizeInvoice = "materials.recognize_invoice";
}

/// <summary>
/// The Materials module, first half (plan/15): «📦 Матеріали» on the platform's engine — the request a foreman
/// writes, the card he checks, the number it gets, the decision the office takes on it, and the screen that says
/// where every request of his stands. Its second half — deliveries, invoices and matching — is part 16, and shares
/// this schema and this module.
/// </summary>
public sealed class MaterialsModule : IBotModule
{
    public string Code => ModuleCodes.Materials;

    public string CallbackPrefix => CallbackPrefixes.Materials;

    public ModuleMenuEntry MenuEntry => new()
    {
        CaptionKey = MaterialsTexts.Menu,
        EntryFlowCode = RequestFlow.FlowCode,
        Roles = [RoleCodes.Foreman],
        SortOrder = 3,
    };

    public IEnumerable<EventDefinition> Events =>
    [
        Event(MaterialsEvents.Created, ErrorLevel.Info),
        Event(MaterialsEvents.Approved, ErrorLevel.Info),
        Event(MaterialsEvents.Rejected, ErrorLevel.Info),
        Event(MaterialsEvents.Cancelled, ErrorLevel.Info),
        Event(MaterialsEvents.SheetImported, ErrorLevel.Info),
        Event(MaterialsEvents.DeliveryRead, ErrorLevel.Info),
        Event(MaterialsEvents.DeliveryUnreadable, ErrorLevel.Notice, needsHuman: true),
        Event(MaterialsEvents.DeliveryRefused, ErrorLevel.Info),
        Event(MaterialsEvents.DeliveryPosted, ErrorLevel.Info),
        Event(MaterialsEvents.Closed, ErrorLevel.Info),
        Event(MaterialsEvents.ActImported, ErrorLevel.Info),
        Event(MaterialsEvents.SheetEdited, ErrorLevel.Info),
        Event(MaterialsEvents.DeliveryReversed, ErrorLevel.Info),
    ];

    public IEnumerable<ResourceManager> Texts => [MaterialsTexts.Resources];

    /// <summary>
    /// The four reports of plan/15 §13 — the sheets of the materials workbook, each also a report of 📈 Звіти. Their
    /// functions ship with the migration <c>Acts</c>; the one question each asks is which objects.
    /// </summary>
    public IEnumerable<ReportDefinition> Reports =>
    [
        Report(MaterialsReports.Positions, "materials.report.positions", MaterialsReportFunctions.Positions, 1, 5000),
        Report(MaterialsReports.Requests, "materials.report.requests", MaterialsReportFunctions.Requests, 2, 5000),
        Report(MaterialsReports.Receipts, "materials.report.receipts", MaterialsReportFunctions.Receipts, 3, 5000),
        Report(MaterialsReports.Acts, "materials.report.acts", MaterialsReportFunctions.Acts, 4, 5000),
    ];

    public Type? DbContextType => typeof(MaterialsDbContext);

    public void ConfigureServices(IServiceCollection services, IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddMigratableContext<MaterialsDbContext>();
        services.TryAddSingleton<IResourceStore, ResourceStore>();
        services.TryAddSingleton<IRequestStore, RequestStore>();
        services.TryAddSingleton<IActStore, ActStore>();
        services.TryAddSingleton<RequestCards>();
        services.TryAddSingleton<RequestService>();
        services.AddSingleton<IFlow, RequestFlow>();
        services.AddSingleton<ICallbackHandler, MaterialsCallbackHandler>();
        services.AddSingleton<IProcessingStatusProvider, MaterialsStatusProvider>();
        services.AddSingleton<IApprovalHandler, RequestApprovalHandler>();

        // The estimator's «📅 Дата доставки» (plan/15 §10): the request card's ✅ opens it.
        services.TryAddSingleton<RequestDecisionFlow>();
        services.AddSingleton<IFlow>(static provider => provider.GetRequiredService<RequestDecisionFlow>());

        // Deliveries, invoices and matching (plan/16): the second half of the module, on the same schema.
        services.TryAddSingleton<IDeliveryStore, DeliveryStore>();
        services.TryAddSingleton<IMatchingMemory, MatchingMemory>();
        services.TryAddSingleton<IInvoiceRecognition, InvoiceRecognition>();
        services.TryAddSingleton<InvoiceMatcher>();

        // Declared to the platform so the start-up check proves its prompt file exists, as every AI task's must
        // (plan/11 §4; until 2026-10-02 only the first photo of the day would have found it missing).
        services.AddSingleton<IAiTaskDescriptor>(new MatchShortlistTask());
        services.TryAddSingleton<DeliveryCards>();
        services.TryAddSingleton<DeliveryService>();
        services.AddSingleton<IJobHandler, InvoiceJob>();

        // The estimator's «✏️ Виправити» on a delivery card (plan/17 §10): a flow in the chat and a form in the Mini App.
        services.TryAddSingleton<DeliveryCorrectionFlow>();
        services.AddSingleton<IFlow>(static provider => provider.GetRequiredService<DeliveryCorrectionFlow>());
        services.AddSingleton<IMiniAppPageProvider, MiniApp.DeliveryFormPage>();
        services.AddSingleton<IApprovalHandler, InvoiceReviewHandler>();
        services.AddSingleton<IApprovalHandler, DeliveryByWordsHandler>();
        services.AddSingleton<IApprovalHandler, UnrequestedDeliveryHandler>();

        // What the office does with a request once it is approved and with what arrives against it; the screens
        // that offer these are the office module's (part 17), and they are found through the operations registry.
        services.AddSingleton<ImportSheetOperation>();
        services.AddSingleton<ImportActOperation>();
        services.TryAddSingleton<MaterialsWorkbook>();
        services.AddSingleton<MaterialsReportOperation>();
        services.AddSingleton<ManualDeliveryOperation>();
        services.AddSingleton<CloseRequestOperation>();
        services.AddSingleton<RequestLimitOperation>();
        services.AddSingleton<IModuleOperation>(static provider => provider.GetRequiredService<ImportSheetOperation>());
        services.AddSingleton<IModuleOperation>(static provider => provider.GetRequiredService<ImportActOperation>());
        services.AddSingleton<IModuleOperation>(static provider => provider.GetRequiredService<MaterialsReportOperation>());
        services.AddSingleton<IModuleOperation>(static provider => provider.GetRequiredService<ManualDeliveryOperation>());
        services.AddSingleton<IModuleOperation>(static provider => provider.GetRequiredService<CloseRequestOperation>());
        services.AddSingleton<IModuleOperation>(static provider => provider.GetRequiredService<RequestLimitOperation>());
        services.AddSingleton<IFlow>(static provider => provider.GetRequiredService<ImportSheetOperation>().Flow);
        services.AddSingleton<IFlow>(static provider => provider.GetRequiredService<ImportActOperation>().Flow);
        services.AddSingleton<IFlow>(static provider => provider.GetRequiredService<MaterialsReportOperation>().Flow);
        services.AddSingleton<IFlow>(static provider => provider.GetRequiredService<ManualDeliveryOperation>().Flow);
        services.AddSingleton<IFlow>(static provider => provider.GetRequiredService<CloseRequestOperation>().Flow);
        services.AddSingleton<IFlow>(static provider => provider.GetRequiredService<RequestLimitOperation>().Flow);

        // The module's page in the Mini App (plan/20): the table of open lines a chat cannot show. It is data, not
        // markup — the shell in IBK.Bots.MiniApp renders it, and this module never references that project.
        services.AddSingleton<IMiniAppPageProvider, MiniApp.RequestsPage>();

        // «📊 Звіт по матеріалах» on the phone (2026-10-15): the report as a page under «📊 Звіти», and the same
        // workbook as the file its button saves.
        services.TryAddSingleton<MiniApp.MaterialsReportPage>();
        services.AddSingleton<IMiniAppPageProvider>(static provider => provider.GetRequiredService<MiniApp.MaterialsReportPage>());
        services.AddSingleton<IMiniAppPageProvider, MiniApp.MaterialsReportFilePage>();
        services.AddSingleton<IMiniAppPageProvider, MiniApp.MaterialsSheetPage>();

        // The estimator's hand on the sheet (plan/15 §14): a position's form and the form of a new one, both answered
        // into the «📖 Відомість» step of the chat, which is the only place that writes.
        services.AddSingleton<IMiniAppPageProvider, MiniApp.SheetPositionFormPage>();
        services.AddSingleton<IMiniAppPageProvider, MiniApp.SheetAddFormPage>();

        // «Нова заявка» as a list (plan/15 §16): the picker the «🧾 Позиції» step opens, answering into that step.
        services.AddSingleton<IMiniAppPageProvider, MiniApp.RequestPickerPage>();

        // «📋 Стан заявок» as a page (plan/15 §17): the requests page in its «mine» dress, and the ❌ form one of its
        // rows opens, answered into the sub-menu step of the chat.
        services.AddSingleton<IMiniAppPageProvider, MiniApp.RequestCancelFormPage>();

        // «📦 Що прийшло» (plan/16 §11): the delivery told on a form, answering into the «Як передати?» step.
        services.AddSingleton<IMiniAppPageProvider, MiniApp.DeliveryPickerPage>();
    }

    /// <summary>
    /// A module's texts are registered under its code, so its event texts are <c>materials.event.&lt;name&gt;</c>
    /// and <c>materials.monitoring.&lt;name&gt;</c> (the decision of part 13).
    /// </summary>
    private static EventDefinition Event(string code, ErrorLevel level, bool needsHuman = false)
    {
        string name = code[(ModuleCodes.Materials.Length + 1)..];
        return new EventDefinition(code, level, ModuleCodes.Materials, "materials.event." + name, "materials.monitoring." + name, needsHuman);
    }

    /// <summary>A report of this module: one question — which objects — and the function behind it (plan/22 §4).</summary>
    private static ReportDefinition Report(string code, string nameKey, string functionName, int sortOrder, int rowLimit) => new()
    {
        Code = code,
        ModuleCode = ModuleCodes.Materials,
        NameKey = nameKey,
        FunctionName = functionName,
        AllowedRoles = [RoleCodes.Office, RoleCodes.Admin],
        RowLimit = rowLimit,
        SortOrder = sortOrder,
        Parameters =
        [
            new ReportParameter { Code = "objects", Type = ReportParameterTypes.ObjectMulti, Required = false, DefaultRule = ReportDefaultRules.All, SortOrder = 1 },
        ],
    };
}

/// <summary>The module's resource file (<c>MaterialsTexts.resx</c> and its two translations); every key starts with <c>materials.</c>.</summary>
public static class MaterialsTexts
{
    public const string Menu = "materials.menu";

    public static ResourceManager Resources { get; } =
        new("IBK.Bots.Materials.Infrastructure.Localization.MaterialsTexts", typeof(MaterialsTexts).Assembly);
}
