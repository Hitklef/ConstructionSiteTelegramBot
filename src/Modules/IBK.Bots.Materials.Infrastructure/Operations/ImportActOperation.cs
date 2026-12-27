using System.Globalization;
using System.Xml;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Files;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Ui;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Flows;

namespace IBK.Bots.Materials.Infrastructure.Operations;

/// <summary>
/// «📑 Акт» (plan/15 §13, 2026-10-13): the estimator uploads the resource sheet of an act of completed work — the
/// same workbook template as the estimate («№ поз.», «Найменування», «Од.», «К-сть»), the quantity being what this
/// act closes — with the act's number and date typed in the chat. An act is what takes material off the site in the
/// materials report: «заактовано» is the sum of them, and the remainder on site is what arrived minus that.
/// </summary>
internal sealed class ImportActOperation(RequestService requests, IActStore acts, IFiles files, ITelegramTransports transports, IUserModuleState state) : IModuleOperation
{
    public const string OperationCode = "materials.import_act";

    public string Code => OperationCode;

    public string ModuleCode => ModuleCodes.Materials;

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Office, RoleCodes.Admin];

    public string CaptionKey => "materials.op.import_act";

    public IFlow Flow { get; } = new ImportActFlow(requests, acts, files, transports, state);
}

/// <summary>Object → the act's number → its date → the workbook → the act stored and the report of what it holds.</summary>
internal sealed class ImportActFlow(RequestService requests, IActStore acts, IFiles files, ITelegramTransports transports, IUserModuleState state) : IFlow
{
    public const string FlowCode = "materials.import_act";

    public const string ObjectStepCode = "object";

    public const string NumberStepCode = "number";

    public const string DateStepCode = "date";

    public const string FileStepCode = "file";

    /// <summary>The draft key of the act's number.</summary>
    public const string NumberKey = "act_no";

    /// <summary>The draft key of the act's date, <c>yyyy-MM-dd</c>.</summary>
    public const string DateKey = "act_date";

    public string Code => FlowCode;

    public string ModuleCode => ModuleCodes.Materials;

    public string MenuKey => "materials.op.import_act";

    public IReadOnlyList<IStep> Steps { get; } =
    [
        new ObjectStep(ObjectStepCode, ModuleCodes.Materials, NumberStepCode, state),
        new ActNumberStep(requests),
        new ActDateStep(),
        new ActFileStep(requests, acts, files, transports),
    ];
}

/// <summary>The act's number, as the estimator writes it: «3», «Акт №3», «12/2026» — at most sixty-four characters.</summary>
internal sealed record ActNumberStep(RequestService Requests) : UiStep(ImportActFlow.NumberStepCode, "materials.act.title", ImportActFlow.DateStepCode)
{
    /// <summary>The column's width (DB_SCHEMA §4).</summary>
    public const int MaximumLength = 64;

    public override StepInput Accepts => StepInput.Text;

    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Task.FromResult(new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text("materials.act.no.what", Requests.ObjectName(context.Draft.ObjectId ?? 0)),
            context.Text("materials.act.no.next"))
        {
            Keyboard = new ScreenKeyboard([]),
        });
    }

    public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        string number = (input.Text ?? string.Empty).Trim();
        if (number.Length == 0 || number.Length > MaximumLength)
        {
            return Task.FromResult(StepResult.Stay(context.Text("materials.act.no.hint", MaximumLength.ToString(CultureInfo.InvariantCulture))));
        }

        context.Draft.Set(ImportActFlow.NumberKey, number);
        return Task.FromResult(Advance());
    }
}

/// <summary>The act's date: today, or a day typed as dd.mm — an act is dated when it is signed, never ahead.</summary>
internal sealed record ActDateStep() : UiStep(ImportActFlow.DateStepCode, "materials.act.title", ImportActFlow.FileStepCode)
{
    private const string TodayAction = "today";

    public override StepInput Accepts => StepInput.Text;

    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        DateOnly today = Formats.Today(context.Clock);
        return Task.FromResult(new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text("materials.act.date.what", context.Draft.Get<string>(ImportActFlow.NumberKey) ?? string.Empty),
            context.Text("materials.act.date.next"))
        {
            Keyboard = ScreenKeyboard.Pairs([context.Option(TodayAction, "date.today", Formats.Day(today))]),
        });
    }

    public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        DateOnly today = Formats.Today(context.Clock);
        DateOnly? chosen = input.IsButton(TodayAction)
            ? today
            : Formats.TryParseDay(input.Text, today, out DateOnly typed) ? typed : null;

        if (chosen is not { } day)
        {
            return Task.FromResult(StepResult.Stay(context.Text("date.format_error")));
        }

        if (day > today)
        {
            return Task.FromResult(StepResult.Stay(context.Text("date.future")));
        }

        context.Draft.Set(ImportActFlow.DateKey, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        return Task.FromResult(Advance());
    }
}

/// <summary>
/// The workbook itself, read by the same tolerant reader as the estimate (part 15's <c>ResourceSheet</c>): the
/// quantity column is this act's figure. The file is kept by the platform (part 12) and the act remembers it, so a
/// figure can always be checked against the paper it came from.
/// </summary>
internal sealed record ActFileStep(RequestService Requests, IActStore Acts, IFiles Files, ITelegramTransports Transports)
    : UiStep(ImportActFlow.FileStepCode, "materials.act.title", null)
{
    public override StepInput Accepts => StepInput.Document;

    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Task.FromResult(new Screen(
            Where(context, ModuleCodes.Materials, TitleKey),
            context.Text(
                "materials.act.file.what",
                context.Draft.Get<string>(ImportActFlow.NumberKey) ?? string.Empty,
                Formats.FullDay(Date(context)),
                context.Site?.Name ?? string.Empty),
            context.Text("materials.act.file.next"))
        {
            Keyboard = new ScreenKeyboard([]),
        });
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (input.Document is not { } document || Transports.Find(context.Bot) is not { } transport)
        {
            return StepResult.Stay(context.Text("materials.act.hint"));
        }

        string inbox = Path.Combine(Path.GetTempPath(), "ibk-materials-inbox");
        Directory.CreateDirectory(inbox);
        DownloadedFile? downloaded = await transport.DownloadAsync(document.FileId, inbox, cancellationToken);
        if (downloaded is null)
        {
            return StepResult.Stay(context.Text("materials.import.failed", context.Text("materials.act.hint")));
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
            Requests.SheetUnreadable(objectId, exception);
            return StepResult.Stay(Failed(context, SheetFailures.NotAWorkbook));
        }

        if (read.Failure is { } failure)
        {
            return StepResult.Stay(Failed(context, failure));
        }

        string number = context.Draft.Get<string>(ImportActFlow.NumberKey) ?? string.Empty;
        DateOnly date = Date(context);
        Result<FileRegistration> registered = await Files.RegisterAsync(
            new NewFile(
                ModuleCodes.Materials,
                FileKinds.Document,
                document.MimeType ?? "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                "akt-" + objectId.ToString(CultureInfo.InvariantCulture),
                1,
                date,
                objectId,
                "act",
                null,
                context.User.Id,
                document.FileId,
                document.FileUniqueId),
            downloaded.Path,
            cancellationToken);

        ActImport import = await Requests.ImportActAsync(
            objectId,
            number,
            date,
            read,
            context.User.Id,
            registered.IsSuccess ? registered.Value.File.Id : null,
            cancellationToken);

        List<string> details = [];
        if (import.Replaced)
        {
            details.Add(context.Text("materials.act.replaced"));
        }

        if (import.OffSheet > 0)
        {
            details.Add(context.Text("materials.act.off_sheet", import.OffSheet.ToString(CultureInfo.InvariantCulture)));
        }

        if (read.Skipped > 0 || read.Duplicates > 0)
        {
            details.Add(context.Text("materials.import.skipped", read.Skipped.ToString(CultureInfo.InvariantCulture), read.Duplicates.ToString(CultureInfo.InvariantCulture)));
        }

        return StepResult.Finish(new FlowResult(
            ProcessingStates.Done,
            context.Text(
                "materials.act.done",
                import.Act.ActNo,
                Formats.FullDay(import.Act.ActDate),
                Requests.ObjectName(objectId),
                import.Act.Positions.ToString(CultureInfo.InvariantCulture)),
            context.Text("materials.act.done.next"))
        {
            Details = details,
            SubjectType = "act",
            SubjectId = import.Act.Id,
        });
    }

    private static DateOnly Date(FlowContext context) =>
        DateOnly.TryParseExact(context.Draft.Get<string>(ImportActFlow.DateKey), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day)
            ? day
            : Formats.Today(context.Clock);

    private static string Failed(FlowContext context, string failure) =>
        context.Text("materials.import.failed", context.Text("materials.import." + failure));

    private static int MaximumRows(FlowContext context)
    {
        int limit = context.Setting<int>(SheetFileStep.MaximumRowsSetting);
        return limit > 0 ? limit : XlsxRows.MaximumRows;
    }
}
