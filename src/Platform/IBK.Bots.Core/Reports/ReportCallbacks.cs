using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Files;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Abstractions.Telegram;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Core.Reports;

/// <summary>
/// The buttons under a finished report (the <c>rp</c> prefix, UI_KIT §3). There are two actions, not three: asking
/// for a file names which one in the argument, because a payload has room for it and two actions that differ by one
/// word are two places to change the day something else is added.
/// </summary>
public static class ReportCallbacks
{
    public const string Prefix = CallbackPrefixes.Reports;

    /// <summary>📄 PDF / 📊 Excel — the argument says which.</summary>
    public const string FileAction = "file";

    /// <summary>🔁 — the same report with the same filters, run again now.</summary>
    public const string AgainAction = "again";

    /// <summary>The short word that travels on the button; the full <c>report_pdf</c> would not fit the rules.</summary>
    public static string Argument(string kind) => kind == ReportFileKinds.Xlsx ? "xlsx" : "pdf";

    public static string Kind(string? argument) => argument == "xlsx" ? ReportFileKinds.Xlsx : ReportFileKinds.Pdf;

    public static string File(long runId, string kind) => CallbackData.Render(Prefix, FileAction, runId, Argument(kind));

    public static string Again(long runId) => CallbackData.Render(Prefix, AgainAction, runId);
}

/// <summary>
/// What the two buttons do (plan/19 §4). Both start with the same question — is this run this person's? — because a
/// payload is a string anybody can type, and a report is the one thing in this system that answers with somebody
/// else's data if it is asked carelessly (SECURITY §3).
/// <para>
/// A file that has been rendered before is re-sent by the id Telegram gave it: no rendering, no upload, and the same
/// document on every phone. One that has not is handed to the <c>core.reports_render</c> job, because rendering a
/// thousand rows is not something a button press waits for.
/// </para>
/// </summary>
public sealed partial class ReportCallbackHandler(
    IReports reports,
    IFiles files,
    IJobs jobs,
    IBotSender sender,
    ReportRenderService rendering,
    Abstractions.Localization.ITexts texts,
    Abstractions.MasterData.IUserDirectory users,
    ILogger<ReportCallbackHandler> logger) : ICallbackHandler
{
    public string Prefix => ReportCallbacks.Prefix;

    public async Task<string?> HandleAsync(CallbackData data, IncomingUpdate update, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(update);

        if (users.FindByTelegramUserId(update.TelegramUserId) is not { CanWork: true } person)
        {
            return null;
        }

        if (await reports.GetAsync(data.Id, cancellationToken) is not { } run || run.UserId != person.Id)
        {
            // Somebody else's run, or none: the same silence either way. A person who forged a payload learns nothing.
            LogRefused(logger, person.Id, data.Id);
            return texts.Resolve("report.gone", person.Language);
        }

        return data.Action switch
        {
            ReportCallbacks.FileAction => await FileAsync(run, person, ReportCallbacks.Kind(data.Argument), update, cancellationToken),
            ReportCallbacks.AgainAction => await AgainAsync(run, person, update, cancellationToken),
            _ => null,
        };
    }

    /// <summary>The document: the cached one when there is one, and a job when there is not.</summary>
    private async Task<string?> FileAsync(
        ReportRun run,
        Abstractions.MasterData.UserInfo person,
        string kind,
        IncomingUpdate update,
        CancellationToken cancellationToken)
    {
        // The cache is this run's own file: a document drawn for the same answers by an earlier run says what the
        // database held then, and «до останнього запису» or «усі» is the same answer every day — so until 2026-10-02
        // 📄 after 🔁 re-sent a document rendered days before while the chat showed today's count.
        if ((kind == ReportFileKinds.Pdf ? run.PdfFileId : run.XlsxFileId) is { } fileId
            && await files.GetAsync(fileId, cancellationToken) is { TelegramFileId: { Length: > 0 } telegramFileId } file)
        {
            DocumentResult sent = await sender.SendDocumentAsync(
                update.Bot,
                update.ChatId,
                new OutgoingDocument(Name(file), file.Mime, TelegramFileId: telegramFileId),
                cancellationToken);

            if (sent.IsSent)
            {
                LogCached(logger, run.Id, kind);
                return null;
            }
        }

        await jobs.EnqueueAsync(
            new NewJob(
                Jobs.JobKinds.ReportsRender,
                ReportRenderService.Payload(run.Id, kind, update.Bot, update.ChatId, person.Id),
                ModuleCode: ModuleCodes.Core,
                DedupeKey: ReportRenderService.DedupeKey(run.Id, kind),
                CorrelationId: update.CorrelationId),
            cancellationToken);

        return texts.Resolve("report.preparing", person.Language);
    }

    /// <summary>🔁: the same question, asked again now. The answers come from the row, never from the screen.</summary>
    private async Task<string?> AgainAsync(
        ReportRun run,
        Abstractions.MasterData.UserInfo person,
        IncomingUpdate update,
        CancellationToken cancellationToken)
    {
        (long RunId, OutgoingMessage Message)? repeated = await rendering.RepeatAsync(run, person, update.Bot, cancellationToken);
        if (repeated is not { } answer)
        {
            return texts.Resolve("report.empty", person.Language);
        }

        await sender.SendNowAsync(update.Bot, update.ChatId, answer.Message, cancellationToken);
        return null;
    }

    /// <summary>The file's name as it lands: what it was called when it was rendered.</summary>
    private static string Name(FileRef file) =>
        file.SubjectLabel.Length > 0 ? file.SubjectLabel : "report." + (file.Kind == FileKinds.ReportXlsx ? "xlsx" : "pdf");

    [LoggerMessage(Level = LogLevel.Information, Message = "Report run {RunId} re-sent from the cache as {Kind}")]
    private static partial void LogCached(ILogger logger, long runId, string kind);

    [LoggerMessage(Level = LogLevel.Warning, Message = "User {UserId} pressed a report button for run {RunId}, which is not theirs")]
    private static partial void LogRefused(ILogger logger, long userId, long runId);
}
