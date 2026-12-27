using System.Globalization;
using System.Xml;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Files;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Ui;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Flows;

namespace IBK.Bots.Materials.Infrastructure.Operations;

/// <summary>
/// Uploading an object's resource sheet (plan/15 §4). The parser and the versioning live in this module because the
/// data is this module's; the screen that offers the operation is the office module's (17), and until it exists the
/// operation is registered, tested and simply not on anybody's menu.
/// </summary>
internal sealed class ImportSheetOperation(RequestService requests, IFiles files, ITelegramTransports transports, IUserModuleState state, IMiniAppLinks links) : IModuleOperation
{
    public const string OperationCode = "materials.import_resource_sheet";

    public string Code => OperationCode;

    public string ModuleCode => ModuleCodes.Materials;

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Office, RoleCodes.Admin];

    public string CaptionKey => "materials.op.import_sheet";

    public IFlow Flow { get; } = new ImportSheetFlow(requests, files, transports, state, links);
}

/// <summary>
/// Object → the workbook → a new current version and the report of what it changed; or, on the same step, the
/// estimator's hand on the sheet through the Mini App (plan/15 §14).
/// </summary>
internal sealed class ImportSheetFlow(RequestService requests, IFiles files, ITelegramTransports transports, IUserModuleState state, IMiniAppLinks links) : IFlow
{
    public const string FlowCode = "materials.import_sheet";

    public const string ObjectStepCode = "object";

    public const string FileStepCode = "file";

    public string Code => FlowCode;

    public string ModuleCode => ModuleCodes.Materials;

    public string MenuKey => "materials.op.import_sheet";

    // The platform's own picker (UI_KIT §4), the same one a foreman gets: it skips itself for a person with one
    // object, pages past ten, hides archived objects and remembers the last choice. Until part 21's review these
    // three office flows had a picker of their own that listed the first ten objects and no more — and the office
    // is exactly who is assigned to more than ten.
    public IReadOnlyList<IStep> Steps { get; } =
    [
        new ObjectStep(ObjectStepCode, ModuleCodes.Materials, FileStepCode, state),
        new SheetFileStep(FileStepCode, requests, files, transports, links),
    ];
}

/// <summary>
/// The workbook itself. It is registered with <c>IFiles</c> before it is read — an uploaded document is a binary
/// the platform owns (part 12), and the version it becomes remembers which file it came from, so a discrepancy can
/// always be checked against the thing that caused it. The same step carries «✏️ Позиції» (plan/15 §14): the sheet
/// page of the Mini App open for editing, whose forms answer back into this step — a position struck off, run out,
/// put back, or a new one under a free number — and the step says what became of each, and stays, for the next.
/// </summary>
internal sealed record SheetFileStep(string Code, RequestService Requests, IFiles Files, ITelegramTransports Transports, IMiniAppLinks Links)
    : UiStep(Code, "materials.import.title", null)
{
    private const string PositionsAction = "positions";

    public override StepInput Accepts => StepInput.Document | StepInput.Buttons | StepInput.WebAppData;

    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        long objectId = context.Draft.ObjectId ?? 0;
        ScreenOption? positions = Links.KeyboardButton(PositionsAction, context.Text("materials.import.positions"), SheetForms.SheetRoute(objectId));
        return Task.FromResult(new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text("materials.import.what", context.Site?.Name ?? string.Empty),
            context.Text("materials.import.next"))
        {
            Details = [context.Text(positions is null ? "materials.import.positions.no_app" : "materials.import.positions.hint")],
            Keyboard = positions is null ? new ScreenKeyboard([]) : new ScreenKeyboard([[positions]]),
        });
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (input.WebAppData is { } sent)
        {
            return StepResult.Stay(await SheetForms.ApplyAsync(context, sent, Requests, cancellationToken));
        }

        if (input.Document is not { } document || Transports.Find(context.Bot) is not { } transport)
        {
            return StepResult.Stay(context.Text("materials.import.hint"));
        }

        string inbox = Path.Combine(Path.GetTempPath(), "ibk-materials-inbox");
        Directory.CreateDirectory(inbox);
        DownloadedFile? downloaded = await transport.DownloadAsync(document.FileId, inbox, cancellationToken);
        if (downloaded is null)
        {
            return StepResult.Stay(context.Text("materials.import.failed", context.Text("materials.import.hint")));
        }

        long objectId = context.Draft.ObjectId ?? 0;
        SheetRead read;
        try
        {
            await using FileStream stream = File.OpenRead(downloaded.Path);
            read = ResourceSheet.Read(XlsxRows.ReadFirstSheet(stream, MaximumRows(context)).Rows);
        }
        catch (SheetTooLongException exception)
        {
            return StepResult.Stay(context.Text("materials.import.too_long", exception.MaximumRows.ToString(CultureInfo.InvariantCulture)));
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or NotSupportedException or XmlException)
        {
            // The person reads what to do about it; the exception itself goes to the log, where it can be read by
            // whoever has to find out why a real export was refused. Until 2026-09-28 the person read the English
            // exception, and a broken part inside the zip (an XmlException) was not caught here at all.
            Requests.SheetUnreadable(objectId, exception);
            return StepResult.Stay(Failed(context, SheetFailures.NotAWorkbook));
        }

        if (read.Failure is { } failure)
        {
            return StepResult.Stay(Failed(context, failure));
        }

        // The workbook is the platform's to keep (part 12), and the version remembers which file it came from, so a
        // discrepancy can always be checked against the thing that caused it.
        Result<FileRegistration> registered = await Files.RegisterAsync(
            new NewFile(
                ModuleCodes.Materials,
                FileKinds.Document,
                document.MimeType ?? "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                "vidomist-" + objectId.ToString(CultureInfo.InvariantCulture),
                1,
                Formats.Today(context.Clock),
                objectId,
                "resource_version",
                null,
                context.User.Id,
                document.FileId,
                document.FileUniqueId),
            downloaded.Path,
            cancellationToken);

        SheetImport import = await Requests.ImportAsync(
            objectId,
            read,
            context.User.Id,
            registered.IsSuccess ? registered.Value.File.Id : null,
            cancellationToken);

        IReadOnlyList<string> report = Requests.Cards.Imported(Requests.ObjectName(objectId), import, context.Language);
        return StepResult.Finish(new FlowResult(ProcessingStates.Done, report[0], null)
        {
            Details = [.. report.Skip(1)],
            SubjectType = "resource_version",
            SubjectId = import.Version.Id,
        });
    }

    /// <summary>The setting that bounds a sheet (plan/05 §4); a value that is not a positive number means the reader's own ceiling.</summary>
    public const string MaximumRowsSetting = "limits.xlsx_max_rows";

    /// <summary>«Не вдалося прочитати файл: …» with the reason in the person's words (<see cref="SheetFailures"/>).</summary>
    private static string Failed(FlowContext context, string failure) =>
        context.Text("materials.import.failed", context.Text("materials.import." + failure));

    private static int MaximumRows(FlowContext context)
    {
        int limit = context.Setting<int>(MaximumRowsSetting);
        return limit > 0 ? limit : XlsxRows.MaximumRows;
    }
}
