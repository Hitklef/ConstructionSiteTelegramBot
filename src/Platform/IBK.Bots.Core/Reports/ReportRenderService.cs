using System.Globalization;
using System.Text.Json;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.Files;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Localization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IBK.Bots.Core.Reports;

/// <summary>What one render was asked for.</summary>
/// <param name="RunId">Which run.</param>
/// <param name="Kind">Which document.</param>
/// <param name="Bot">Which bot sends it.</param>
/// <param name="ChatId">To which chat.</param>
/// <param name="UserId">Who asked, so the file is theirs in the registry.</param>
public sealed record ReportRenderRequest(long RunId, string Kind, string Bot, long ChatId, long UserId);

/// <summary>
/// Turning a run into a document and getting it to a phone (plan/19 §4). Core does not know how a PDF is drawn: it
/// asks whichever <see cref="IReportRenderer"/> the Host registered for that kind, and if the Host registered none —
/// a process built without <c>IBK.Bots.Reporting</c> — the person is told the format is not available rather than
/// left waiting.
/// <para>
/// The order is: render, send, register. Sending first is what makes the cache possible at all — Telegram's file id
/// only exists after the upload, and it is that id, stored on the row, that makes the second person's ▶ 📄 free.
/// </para>
/// </summary>
public sealed partial class ReportRenderService(
    IReports reports,
    ReportService service,
    ReportCards cards,
    IFiles files,
    IBotSender sender,
    IUserDirectory users,
    ITexts texts,
    IClock clock,
    IOptions<StorageOptions> storage,
    IEnumerable<IReportRenderer> renderers,
    ILogger<ReportRenderService> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IReadOnlyList<IReportRenderer> _renderers = [.. renderers];

    /// <summary>Where a rendered file waits between being written and being handed to the files service.</summary>
    public string WorkDirectory => Path.Combine(storage.Value.DataDirectory, "reports");

    public static string Payload(long runId, string kind, string bot, long chatId, long userId) =>
        JsonSerializer.Serialize(new ReportRenderRequest(runId, kind, bot, chatId, userId), Json);

    /// <summary>One render of one run for one chat: pressing 📄 twice queues one job, not two.</summary>
    public static string DedupeKey(long runId, string kind) =>
        string.Create(CultureInfo.InvariantCulture, $"report:render:{runId}:{kind}");

    public static ReportRenderRequest? Read(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ReportRenderRequest>(payload, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The whole of the job: run the report again, draw it, send it, remember it. Running it again rather than
    /// keeping the rows in memory is deliberate — a job may start minutes after the button was pressed, and the
    /// honest document is the one that matches the database when it was drawn.
    /// </summary>
    public async Task RenderAsync(ReportRenderRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (users.FindById(request.UserId) is not { } person)
        {
            return;
        }

        if (_renderers.FirstOrDefault(renderer => renderer.Kind == request.Kind) is not { } renderer)
        {
            await SayAsync(request, texts.Resolve("report.format_unavailable", person.Language), cancellationToken);
            LogNoRenderer(logger, request.Kind);
            return;
        }

        if (await reports.GetAsync(request.RunId, cancellationToken) is not { } run
            || await service.RebuildAsync(run, person.Language, cancellationToken) is not { } rebuilt)
        {
            await SayAsync(request, texts.Resolve("report.gone", person.Language), cancellationToken);
            return;
        }

        (ReportInfo report, ReportTable table) = rebuilt;
        byte[] content = await renderer.RenderAsync(table, person.Language, cancellationToken);

        string name = cards.FileName(report, ReportAnswers.Parse(run.Parameters), request.Kind, person.Language);
        Directory.CreateDirectory(WorkDirectory);
        string path = Path.Combine(WorkDirectory, string.Create(CultureInfo.InvariantCulture, $"{run.Id}-{request.Kind}-{Guid.NewGuid():N}"));
        await File.WriteAllBytesAsync(path, content, cancellationToken);

        try
        {
            DocumentResult sent = await sender.SendDocumentAsync(
                request.Bot,
                request.ChatId,
                new OutgoingDocument(name, ReportFileKinds.MimeType(request.Kind), Path: path, Caption: table.Title + " · " + table.Filters),
                cancellationToken);

            if (!sent.IsSent)
            {
                LogSendFailed(logger, run.Id, request.Kind, sent.Send.Error ?? string.Empty);
                return;
            }

            // Registered with Telegram's own ids, which is what makes the next press of this button free.
            Result<FileRegistration> registered = await files.RegisterAsync(
                new NewFile(
                    ModuleCodes.Core,
                    request.Kind == ReportFileKinds.Xlsx ? FileKinds.ReportXlsx : FileKinds.ReportPdf,
                    ReportFileKinds.MimeType(request.Kind),
                    name,
                    PageNo: 0,
                    Date: Formats.Today(clock),
                    SubjectType: "report_run",
                    SubjectId: run.Id,
                    CreatedBy: request.UserId,
                    TelegramFileId: sent.FileId,
                    TelegramFileUniqueId: sent.FileUniqueId),
                path,
                cancellationToken);

            if (registered.IsSuccess)
            {
                await reports.AttachAsync(run.Id, request.Kind, registered.Value.File.Id, cancellationToken);
                LogRendered(logger, run.Id, request.Kind, content.Length);
            }
        }
        finally
        {
            // RegisterAsync moves the file into the buffer; anything left here is a send that never happened.
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    /// <summary>
    /// 🔁: the same report with the same answers, run now. It returns the message rather than sending it, so the
    /// caller decides where it goes — and <see langword="null"/> when the answer this time is "nothing", which is a
    /// real answer and not a failure.
    /// </summary>
    public async Task<(long RunId, OutgoingMessage Message)?> RepeatAsync(
        ReportRun previous,
        UserInfo person,
        string bot,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(person);

        if (await service.RebuildAsync(previous, person.Language, cancellationToken) is not { } rebuilt)
        {
            return null;
        }

        (ReportInfo report, ReportTable table) = rebuilt;
        long runId = await reports.StartAsync(report.Id, person.Id, previous.Parameters, cancellationToken);
        await reports.FinishAsync(runId, ReportRunStatuses.Done, 0, table.Rows.Count, table.Truncated, null, cancellationToken);

        string text = string.Join(
            "\n",
            new[] { "📊 " + table.Title + " · " + table.Filters }.Concat(cards.Summary(table, person.Language)));

        return (runId, new OutgoingMessage(text)
        {
            InlineKeyboard = new InlineKeyboard([[.. service.Actions(runId, person.Language).Select(static button => new InlineButton(button.Caption, button.Data, button.WebAppUrl))]]),
        });
    }

    private async Task SayAsync(ReportRenderRequest request, string text, CancellationToken cancellationToken) =>
        await sender.SendNowAsync(request.Bot, request.ChatId, new OutgoingMessage(text), cancellationToken);

    [LoggerMessage(Level = LogLevel.Information, Message = "Report run {RunId} rendered as {Kind}, {Bytes} byte(s)")]
    private static partial void LogRendered(ILogger logger, long runId, string kind, int bytes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Report run {RunId} could not be sent as {Kind}: {Error}")]
    private static partial void LogSendFailed(ILogger logger, long runId, string kind, string error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No renderer is registered for {Kind}; the report was not drawn")]
    private static partial void LogNoRenderer(ILogger logger, string kind);
}

/// <summary>
/// <c>core.reports_render</c> (plan/19 §4): one document, off the conversation's thread. Rendering a thousand rows
/// is a second or two of work and a file of a few hundred kilobytes, and neither belongs in the second a button
/// press is allowed to take.
/// </summary>
public sealed class ReportRenderJob(ReportRenderService rendering) : IJobHandler
{
    public string Kind => Jobs.JobKinds.ReportsRender;

    public Task RunAsync(JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        return ReportRenderService.Read(context.Payload) is { } request
            ? rendering.RenderAsync(request, cancellationToken)
            : Task.CompletedTask;
    }
}
