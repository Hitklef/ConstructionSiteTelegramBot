using System.Globalization;
using System.Text.Json;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Files;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Notifications;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Conversation;
using IBK.Bots.Core.Dispatch;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Notifications;
using IBK.Bots.Expenses.Application.Abstractions;
using IBK.Bots.Expenses.Application.Prepared;
using IBK.Bots.Expenses.Infrastructure.Callbacks;
using IBK.Bots.Expenses.Infrastructure.Persistence;
using IBK.Bots.Expenses.Infrastructure.Persistence.Entities;
using Microsoft.Extensions.Logging;

namespace IBK.Bots.Expenses.Infrastructure.Submissions;

/// <summary>
/// What happens to a submission from the moment a foreman hands it in to the moment its records are written or it is
/// let go (plan/13 §4): the row, the job and the acknowledgement; the recognition and the rules that decide between a
/// card and a direct write; ✅, ❌, the corrections and the answers; the cancel window. Steps, the job and the callback
/// handler are thin — they call in here, and the module's behaviour has one home.
/// </summary>
public sealed partial class SubmissionService(
    ISubmissionStore submissions,
    IRecordStore records,
    IReceiptIndex receiptIndex,
    IExpenseRecognition recognition,
    IFiles files,
    ITelegramTransports transports,
    BotRegistry bots,
    IJobs jobs,
    INotifyUser notify,
    IBotSender sender,
    ScreenRenderer renderer,
    StatusMessageRenderer statuses,
    IUserDirectory users,
    ISettings settings,
    PolicyGate policy,
    ITexts texts,
    IClock clock,
    IAudit audit,
    IIncidentService incidents,
    ExpenseCards cards,
    ILogger<SubmissionService> logger)
{
    /// <summary>The flow codes whose <c>confirm.*</c> policy decides whether a card is shown (plan/05 §4).</summary>
    public const string TextPolicyFlow = "expense_text";

    public const string PhotoPolicyFlow = "expense_photo";

    /// <summary>plan/05 §4: how long after writing a person may still cancel.</summary>
    public const string CancelWindowSetting = "expenses.cancel_window_minutes";

    /// <summary>SECURITY §4: how many submissions one person may have in flight.</summary>
    public const string PendingPerUserSetting = "flood.pending_heavy_per_user";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The module's texts and cards, for the steps that draw lists of their own.</summary>
    public ExpenseCards Cards => cards;

    /// <summary>The submissions this person still has in flight since the start of the day — what the flood cap counts.</summary>
    public async Task<int> PendingAsync(long userId, CancellationToken cancellationToken)
    {
        DateTimeOffset since = Formats.FromKyiv(Formats.Today(clock), TimeOnly.MinValue);
        IReadOnlyList<Submission> open = await submissions.OpenSinceAsync(userId, since, cancellationToken);
        return open.Count(static submission => submission.Status is SubmissionStatuses.Received or SubmissionStatuses.Processing);
    }

    /// <summary>
    /// A foreman handed something in (plan/13 §4): one row, one job, one acknowledgement — and nothing else on their
    /// thread. The same Telegram message twice makes one row and one job.
    /// </summary>
    public async Task<Submission> SubmitAsync(FlowContext context, string kind, int messageId, string? text, IncomingPhoto? photo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        long botId = bots.Require(context.Bot);
        long objectId = context.Draft.ObjectId ?? throw new InvalidOperationException("The record flow reached the submission without an object.");
        Guid correlationId = CorrelationScope.Id ?? CorrelationScope.New();

        (Submission submission, bool isNew) = await submissions.CreateAsync(
            new NewSubmission(botId, context.ChatId, messageId, context.User.Id, objectId, kind, text, photo?.FileId, photo?.FileUniqueId, correlationId),
            clock.UtcNow,
            cancellationToken);

        if (!isNew)
        {
            LogDuplicateMessage(logger, submission.Id, messageId);
            return submission;
        }

        await jobs.EnqueueAsync(new NewJob(ExpensesJobs.ProcessSubmission, Payload(submission.Id), null, ModuleCodes.Expenses, DedupeKey(submission.Id, 0), correlationId), cancellationToken);

        int? acknowledged = await notify.AcknowledgeAsync(
            ExpenseCards.Subject(submission, texts, context.Language),
            context.Bot,
            context.ChatId,
            submission.IsPhoto ? "expenses.ack.photo" : "expenses.ack.text",
            null,
            cancellationToken);

        if (acknowledged is { } card)
        {
            await submissions.SetCardAsync(submission.Id, card, cancellationToken);
        }

        return submission with { CardMessageId = acknowledged };
    }

    /// <summary>
    /// The job's body (plan/13 §4): read the photo or the words, prepare the records, and either show the card or
    /// write at once. Throws for a transient failure so the scheduler retries; on the last attempt it closes the
    /// submission as failed and tells the person with a code.
    /// </summary>
    public async Task ProcessAsync(long submissionId, int attempt, CancellationToken cancellationToken)
    {
        Submission? submission = await submissions.FindAsync(submissionId, cancellationToken);
        if (submission is null || !SubmissionStatuses.IsOpen(submission.Status))
        {
            return;
        }

        if (!await submissions.MarkProcessingAsync(submission.Id, cancellationToken))
        {
            return;
        }

        UserInfo? person = users.FindById(submission.UserId);
        string language = person?.Language ?? Languages.Default;
        RecognitionRequest request = new(
            submission.Id,
            submission.UserId,
            submission.CorrelationId,
            language,
            submission.RawText,
            DateOnly.FromDateTime(Formats.Local(submission.ReceivedAt).DateTime),
            submission.Prepared is { Answers.Count: > 0 } prior ? prior : null);

        RecognitionOutcome outcome;
        if (submission.IsPhoto)
        {
            string? path = await PhotoPathAsync(submission, attempt, cancellationToken);
            if (path is null)
            {
                return;
            }

            outcome = await recognition.ReadPhotoAsync(request, path, cancellationToken);
        }
        else
        {
            outcome = await recognition.ReadTextAsync(request, cancellationToken);
        }

        switch (outcome)
        {
            case RecognitionOutcome.Recognized recognized:
                await PrepareAsync(submission, recognized, request.ReceivedOn, language, cancellationToken);
                return;

            case RecognitionOutcome.PhotoRejected rejected:
                await UnrecognizedAsync(submission, rejected.Code, rejected.Detail, language, cancellationToken);
                return;

            case RecognitionOutcome.Unavailable unavailable:
                await TransientAsync(submission, unavailable.Error, attempt, language, cancellationToken);
                return;

            case RecognitionOutcome.Failed failed:
                await TransientAsync(submission, failed.Error, attempt, language, cancellationToken);
                return;

            default:
                throw new InvalidOperationException($"Unknown recognition outcome {outcome.GetType().Name}.");
        }
    }

    /// <summary>✅ on the card: the prepared records are written, without a second call to the model.</summary>
    public async Task<string> ConfirmAsync(long submissionId, UserInfo actor, int? cardMessageId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);

        Submission? submission = await OwnAsync(submissionId, actor, cancellationToken);
        if (submission is null)
        {
            return texts.Resolve("callback.expired", actor.Language);
        }

        // A stale card — cancelled, written, or a question — is "already handled"; "already written" is for the race
        // where two presses reach the store together and the second finds nothing to claim.
        if (submission.Status != SubmissionStatuses.NeedsConfirmation || submission.Prepared is not { HasItems: true } prepared || prepared.IsQuestion)
        {
            return texts.Resolve("callback.expired", actor.Language);
        }

        IReadOnlyList<ExpenseRecord> written = await records.WriteAsync(submission, prepared, clock.UtcNow, cancellationToken);
        if (written.Count == 0)
        {
            return texts.Resolve("expenses.toast.already", actor.Language);
        }

        await WrittenAsync(submission, prepared, written, confirmationSkipped: false, cardMessageId, actor.Language, cancellationToken);
        return texts.Resolve("expenses.toast.written", actor.Language);
    }

    /// <summary>❌ on the card: the submission is closed, nothing is written, the card says so.</summary>
    public async Task<string> CancelAsync(long submissionId, UserInfo actor, int? cardMessageId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);

        Submission? submission = await OwnAsync(submissionId, actor, cancellationToken);
        if (submission is null || !await submissions.FinishAsync(submission.Id, SubmissionStatuses.Cancelled, null, clock.UtcNow, cancellationToken))
        {
            return texts.Resolve("callback.expired", actor.Language);
        }

        await audit.RecordAsync(Audit("submission.cancelled", submission, actor.Id), cancellationToken);
        await incidents.RecordAsync(
            new AppError(ExpensesEvents.Cancelled, ErrorLevel.Info, $"submission #{submission.Id} cancelled before writing"),
            Context(submission, actor.Id),
            cancellationToken);
        await ShowAsync(submission, cards.Cancelled(submission, actor.Language), null, cardMessageId, actor.Language, cancellationToken);
        return texts.Resolve("expenses.toast.cancelled", actor.Language);
    }

    /// <summary>↩️ on a written result, or in "my records": every record of the submission is cancelled while the window is open.</summary>
    public async Task<string> UndoAsync(long submissionId, UserInfo actor, int? cardMessageId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);

        Submission? submission = await OwnAsync(submissionId, actor, cancellationToken);
        if (submission is null)
        {
            return texts.Resolve("callback.expired", actor.Language);
        }

        IReadOnlyList<ExpenseRecord> written = [.. (await records.OfSubmissionAsync(submission.Id, cancellationToken)).Where(static record => record.IsWritten)];
        if (written.Count == 0)
        {
            return texts.Resolve("callback.expired", actor.Language);
        }

        int window = CancelWindow(actor.Id, submission.ObjectId);
        DateTimeOffset now = clock.UtcNow;
        if (written.Any(record => now - record.WrittenAt > TimeSpan.FromMinutes(window)))
        {
            return texts.Resolve("expenses.toast.window", actor.Language, window);
        }

        List<ExpenseRecord> cancelled = [];
        foreach (ExpenseRecord record in written)
        {
            if (await records.CancelAsync(record.Id, actor.Id, null, now, cancellationToken))
            {
                cancelled.Add(record);
            }
        }

        if (cancelled.Count == 0)
        {
            return texts.Resolve("callback.expired", actor.Language);
        }

        await audit.RecordAsync(Audit("records.cancelled", submission, actor.Id, cancelled.Select(static record => record.Id)), cancellationToken);
        await incidents.RecordAsync(
            new AppError(ExpensesEvents.Cancelled, ErrorLevel.Info, $"{cancelled.Count} record(s) of submission #{submission.Id} cancelled by the foreman"),
            Context(submission, actor.Id),
            cancellationToken);
        await ShowAsync(submission, cards.RecordsCancelled(submission, cancelled, actor.Language), null, cardMessageId, actor.Language, cancellationToken);
        return texts.Resolve("expenses.toast.cancelled", actor.Language);
    }

    /// <summary>Whether ↩️ still applies to a submission's records for this person, right now.</summary>
    public bool CanUndo(UserInfo actor, long objectId, IReadOnlyList<ExpenseRecord> written)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(written);

        TimeSpan window = TimeSpan.FromMinutes(CancelWindow(actor.Id, objectId));
        DateTimeOffset now = clock.UtcNow;
        return written.Count > 0 && written.All(record => record.IsWritten && now - record.WrittenAt <= window);
    }

    public int CancelWindow(long userId, long? objectId)
    {
        int minutes = settings.Resolve<int>(CancelWindowSetting, userId, objectId);
        return minutes > 0 ? minutes : 60;
    }

    /// <summary>The card's inline keyboard changes: ✏️ shows the menu, ◀️ brings the three buttons back.</summary>
    public async Task<string?> ShowMenuAsync(long submissionId, UserInfo actor, int cardMessageId, string menu, string? argument, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);

        Submission? submission = await OwnAsync(submissionId, actor, cancellationToken);
        if (submission?.Prepared is not { } prepared || submission.Status != SubmissionStatuses.NeedsConfirmation)
        {
            return texts.Resolve("callback.expired", actor.Language);
        }

        string language = actor.Language;
        FlowResult card = prepared.IsQuestion ? cards.Question(submission, prepared, language) : cards.Confirmation(submission, prepared, language);
        IReadOnlyList<IReadOnlyList<ScreenButton>>? inline = menu switch
        {
            ExpensesCallbacks.CardAction => null,
            ExpensesCallbacks.FixAction => Menu(submission, language),
            ExpensesCallbacks.AmountAction when prepared.Items.Count == 1 => Keypad(submission, 0, string.Empty, language),
            ExpensesCallbacks.AmountAction => Items(submission, prepared, static (id, index) => ExpensesCallbacks.Amount(id, index), language),
            ExpensesCallbacks.NameAction => Items(submission, prepared, static (id, index) => ExpensesCallbacks.Name(id, index), language),
            ExpensesCallbacks.KeyAction when ExpensesCallbacks.TryParseItem(argument, out int item, out string digits) && item < prepared.Items.Count => Keypad(submission, item, digits, language),
            ExpensesCallbacks.CurrencyAction => Currencies(submission, language),
            _ => null,
        };

        if (menu is ExpensesCallbacks.KeyAction && inline is not null && ExpensesCallbacks.TryParseItem(argument, out int index, out string typed))
        {
            // The keypad shows what has been typed so far, in the card's own text.
            card = card with { Next = texts.Resolve("expenses.keypad.what", language, prepared.Items[index].Name, ExpensesCallbacks.Display(typed)) };
        }

        await ShowAsync(submission, card, inline, cardMessageId, language, cancellationToken);
        return null;
    }

    /// <summary>The keypad's ✅: one item's amount is replaced and the card is drawn again with its warnings recomputed.</summary>
    public async Task<string?> SetAmountAsync(long submissionId, int item, long amountKop, UserInfo actor, int cardMessageId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);

        return await CorrectAsync(submissionId, actor, cardMessageId, prepared =>
            item < prepared.Items.Count && amountKop > 0 ? prepared.WithAmount(item, amountKop) : null, cancellationToken);
    }

    public async Task<string?> SetNameAsync(long submissionId, int item, string name, UserInfo actor, int? cardMessageId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);

        string trimmed = name.Trim();
        return await CorrectAsync(submissionId, actor, cardMessageId, prepared =>
            item < prepared.Items.Count && trimmed.Length > 0 ? prepared.WithName(item, trimmed.Length > 500 ? trimmed[..500] : trimmed) : null, cancellationToken);
    }

    public Task<string?> SetDateAsync(long submissionId, DateOnly day, UserInfo actor, int? cardMessageId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return CorrectAsync(submissionId, actor, cardMessageId, prepared => prepared.WithDate(day), cancellationToken);
    }

    public Task<string?> SetCurrencyAsync(long submissionId, string currency, UserInfo actor, int cardMessageId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        string code = currency.ToUpperInvariant();
        return CorrectAsync(submissionId, actor, cardMessageId, prepared => Currencies().Contains(code, StringComparer.Ordinal) ? prepared.WithCurrency(code) : null, cancellationToken);
    }

    /// <summary>The person answered the model's question: the answer is kept and the recognition runs again with it.</summary>
    public async Task<string?> AnswerAsync(long submissionId, string answer, UserInfo actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);

        Submission? submission = await OwnAsync(submissionId, actor, cancellationToken);
        if (submission?.Prepared is not { } prepared || submission.Status != SubmissionStatuses.NeedsConfirmation)
        {
            return texts.Resolve("callback.expired", actor.Language);
        }

        if (!await submissions.SavePreparedAsync(submission.Id, prepared.WithAnswer(answer.Trim()), null, null, SubmissionStatuses.Received, cancellationToken))
        {
            return texts.Resolve("callback.expired", actor.Language);
        }

        await jobs.EnqueueAsync(new NewJob(ExpensesJobs.ProcessSubmission, Payload(submission.Id), null, ModuleCodes.Expenses, DedupeKey(submission.Id, (prepared.Answers?.Count ?? 0) + 1), submission.CorrelationId), cancellationToken);
        return null;
    }

    /// <summary>📷 Інше фото: the submission forgets the old photo and is read again from the new one.</summary>
    public async Task<string?> ReplacePhotoAsync(long submissionId, IncomingPhoto photo, string? caption, UserInfo actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(photo);
        ArgumentNullException.ThrowIfNull(actor);

        Submission? submission = await OwnAsync(submissionId, actor, cancellationToken);
        if (submission is null || !submission.IsPhoto || !SubmissionStatuses.IsOpen(submission.Status))
        {
            return texts.Resolve("callback.expired", actor.Language);
        }

        if (!await submissions.ReplacePhotoAsync(submission.Id, photo.FileId, photo.FileUniqueId, caption, cancellationToken))
        {
            return texts.Resolve("callback.expired", actor.Language);
        }

        await jobs.EnqueueAsync(new NewJob(ExpensesJobs.ProcessSubmission, Payload(submission.Id), null, ModuleCodes.Expenses, "expenses:submission:" + submission.Id.ToString(CultureInfo.InvariantCulture) + ":photo:" + photo.FileUniqueId, submission.CorrelationId), cancellationToken);
        return null;
    }

    /// <summary>
    /// Whether this photo is already a record or an open submission: the same picture twice within a minute (the
    /// first still ⏳ or ❓) used to make two cards, both writable; plan/13 §4 refuses the second before any work.
    /// </summary>
    public async Task<bool> SeenBeforeAsync(string tgFileUniqueId, CancellationToken cancellationToken) =>
        await WrittenBeforeAsync(tgFileUniqueId, cancellationToken) is not null
        || await submissions.HasOpenPhotoAsync(tgFileUniqueId, cancellationToken);

    public Task<long?> WrittenBeforeAsync(string tgFileUniqueId, CancellationToken cancellationToken) =>
        receiptIndex.FindByPhotoAsync(tgFileUniqueId, cancellationToken);

    /// <summary>What the person sent today — open submissions and written or cancelled records — newest first.</summary>
    public async Task<IReadOnlyList<(Submission Submission, IReadOnlyList<ExpenseRecord> Records)>> TodayAsync(long userId, DateOnly day, CancellationToken cancellationToken)
    {
        DateTimeOffset from = Formats.FromKyiv(day, TimeOnly.MinValue);
        DateTimeOffset to = from.AddDays(1);
        IReadOnlyList<ExpenseRecord> written = await records.WrittenBetweenAsync(userId, from, to, cancellationToken);
        IReadOnlyList<Submission> open = await submissions.OpenSinceAsync(userId, from, cancellationToken);

        List<(Submission, IReadOnlyList<ExpenseRecord>)> items = [];
        foreach (IGrouping<long, ExpenseRecord> group in written.GroupBy(static record => record.SubmissionId))
        {
            if (await submissions.FindAsync(group.Key, cancellationToken) is { } submission)
            {
                items.Add((submission, [.. group]));
            }
        }

        items.AddRange(open.Where(submission => submission.ReceivedAt < to).Select(submission => (submission, (IReadOnlyList<ExpenseRecord>)[])));
        return [.. items.OrderByDescending(static item => item.Item1.ReceivedAt).ThenByDescending(static item => item.Item1.Id)];
    }

    public static string Payload(long submissionId) => JsonSerializer.Serialize(new JobPayload(submissionId), Json);

    public static long? ReadPayload(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<JobPayload>(payload, Json)?.Id;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static IReadOnlyList<string> Currencies() => ["UAH", "EUR", "USD", "PLN"];

    private static string DedupeKey(long submissionId, int round) =>
        string.Create(CultureInfo.InvariantCulture, $"expenses:submission:{submissionId}:process:{round}");

    /// <summary>The photo in the platform's buffer — downloaded from Telegram and registered on the first run.</summary>
    private async Task<string?> PhotoPathAsync(Submission submission, int attempt, CancellationToken cancellationToken)
    {
        if (submission.FileId is { } fileId && await files.GetAsync(fileId, cancellationToken) is { LocalPath: { Length: > 0 } known } && File.Exists(known))
        {
            return known;
        }

        if (submission.TgFileId is not { Length: > 0 } telegramFileId)
        {
            await UnrecognizedAsync(submission, null, "the submission has no photo", users.FindById(submission.UserId)?.Language ?? Languages.Default, cancellationToken);
            return null;
        }

        string? bot = bots.Find(submission.BotId);
        ITelegramTransport? transport = bot is null ? null : transports.Find(bot);
        if (transport is null)
        {
            throw new InvalidOperationException($"Bot #{submission.BotId} of submission #{submission.Id} has no transport in this process.");
        }

        string inbox = Path.Combine(Path.GetTempPath(), "ibk-expenses-inbox");
        Directory.CreateDirectory(inbox);
        DownloadedFile? downloaded = await transport.DownloadAsync(telegramFileId, inbox, cancellationToken);
        if (downloaded is null)
        {
            await TransientAsync(submission, new AppError("expenses.photo_download_failed", ErrorLevel.Error, "Telegram did not hand the photo over"), attempt, users.FindById(submission.UserId)?.Language ?? Languages.Default, cancellationToken);
            return null;
        }

        try
        {
            Result<FileRegistration> registered = await files.RegisterAsync(
                new NewFile(
                    ModuleCodes.Expenses,
                    FileKinds.Photo,
                    "image/jpeg",
                    "exp-" + submission.Id.ToString("000000", CultureInfo.InvariantCulture),
                    1,
                    DateOnly.FromDateTime(Formats.Local(submission.ReceivedAt).DateTime),
                    submission.ObjectId,
                    "submission",
                    submission.Id,
                    submission.UserId,
                    telegramFileId,
                    submission.TgFileUniqueId ?? downloaded.FileUniqueId,
                    submission.CorrelationId),
                downloaded.Path,
                cancellationToken);

            if (!registered.IsSuccess)
            {
                // The storage is full or the file is not one: the person is told what happened, not asked to wait.
                await UnrecognizedAsync(submission, registered.Error!.Code, registered.Error.Detail, users.FindById(submission.UserId)?.Language ?? Languages.Default, cancellationToken);
                return null;
            }

            await submissions.SetFileAsync(submission.Id, registered.Value.File.Id, cancellationToken);
            return registered.Value.File.LocalPath;
        }
        finally
        {
            if (File.Exists(downloaded.Path))
            {
                File.Delete(downloaded.Path);
            }
        }
    }

    /// <summary>The model answered: prepare, judge, and either ask, show the card or write.</summary>
    private async Task PrepareAsync(Submission submission, RecognitionOutcome.Recognized recognized, DateOnly receivedOn, string language, CancellationToken cancellationToken)
    {
        PreparedSubmission prepared = PreparedSubmission.From(recognized.Expense, receivedOn, submission.Prepared?.Answers, submission.Prepared?.Asked);

        if (prepared.IsQuestion)
        {
            if (await submissions.SavePreparedAsync(submission.Id, prepared, recognized.AiRunId, recognized.OcrSummary, SubmissionStatuses.NeedsConfirmation, cancellationToken))
            {
                await ShowAsync(submission, cards.Question(submission, prepared, language), null, submission.CardMessageId, language, cancellationToken);
            }

            return;
        }

        bool duplicate = await receiptIndex.HasSimilarAsync(submission.ObjectId, prepared.TotalKop, RecordStore.NormalizeVendor(prepared.Vendor), prepared.ExpenseDate, cancellationToken);
        prepared = prepared.WithWarnings(SubmissionDoubts.Evaluate(prepared, Thresholds(submission), duplicate));

        bool confirms = policy.Confirms(submission.IsPhoto ? PhotoPolicyFlow : TextPolicyFlow, submission.UserId, submission.ObjectId);
        if (confirms || prepared.Warnings.Count > 0)
        {
            if (await submissions.SavePreparedAsync(submission.Id, prepared, recognized.AiRunId, recognized.OcrSummary, SubmissionStatuses.NeedsConfirmation, cancellationToken))
            {
                await ShowAsync(submission, cards.Confirmation(submission, prepared, language), null, submission.CardMessageId, language, cancellationToken);
            }

            return;
        }

        // The admin switched the card off and nothing is doubtful: written at once, and the message says so (PolicyGate).
        // Unless the person closed the submission while the model was reading — then nothing is written (2026-10-02).
        if (!await submissions.SavePreparedAsync(submission.Id, prepared, recognized.AiRunId, recognized.OcrSummary, SubmissionStatuses.Processing, cancellationToken))
        {
            LogClosedMeanwhile(logger, submission.Id);
            return;
        }

        IReadOnlyList<ExpenseRecord> written = await records.WriteAsync(submission, prepared, clock.UtcNow, cancellationToken);
        if (written.Count > 0)
        {
            await WrittenAsync(submission, prepared, written, confirmationSkipped: true, submission.CardMessageId, language, cancellationToken);
        }
    }

    private async Task WrittenAsync(Submission submission, PreparedSubmission prepared, IReadOnlyList<ExpenseRecord> written, bool confirmationSkipped, int? cardMessageId, string language, CancellationToken cancellationToken)
    {
        await audit.RecordAsync(Audit("records.written", submission, submission.UserId, written.Select(static record => record.Id)), cancellationToken);
        await incidents.RecordAsync(
            new AppError(ExpensesEvents.Written, ErrorLevel.Info, $"submission #{submission.Id}: {written.Count} record(s), {ExpenseCards.Money(prepared.TotalKop, prepared.Currency, Languages.Default)}"),
            Context(submission, submission.UserId),
            cancellationToken);
        await ShowAsync(submission, cards.Written(submission, prepared, CancelWindow(submission.UserId, submission.ObjectId), confirmationSkipped, language), null, cardMessageId, language, cancellationToken);
    }

    private async Task UnrecognizedAsync(Submission submission, string? code, string detail, string language, CancellationToken cancellationToken)
    {
        await submissions.FinishAsync(submission.Id, SubmissionStatuses.Unrecognized, code, clock.UtcNow, cancellationToken);
        await incidents.RecordAsync(
            new AppError(ExpensesEvents.Unrecognized, ErrorLevel.Info, $"submission #{submission.Id}: {code ?? "no items"} — {detail}"),
            Context(submission, submission.UserId),
            cancellationToken);
        await ShowAsync(submission, cards.Unrecognized(submission, code, language), null, submission.CardMessageId, language, cancellationToken);
    }

    /// <summary>A failure that may pass: the scheduler retries; the person hears only when the attempts are spent (NOTIFICATIONS §5).</summary>
    private async Task TransientAsync(Submission submission, AppError error, int attempt, string language, CancellationToken cancellationToken)
    {
        // AI switched off, or the month's budget spent: no retry cures it, so the person hears now rather than after
        // five attempts a minute apart that each cost a ledger row (2026-10-02).
        if (attempt < JobRetries.MaximumAttempts && !AiErrors.IsFinal(error.Code))
        {
            throw new InvalidOperationException($"Submission #{submission.Id}: {error.Code} — {error.Detail}; attempt {attempt} of {JobRetries.MaximumAttempts}.");
        }

        await submissions.FinishAsync(submission.Id, SubmissionStatuses.Failed, error.Code, clock.UtcNow, cancellationToken);

        // The incident's user message — what happened, what now, the code — goes on the card in the person's language.
        Incident incident = await incidents.RecordAsync(
            new AppError(ExpensesEvents.Failed, ErrorLevel.Error, $"submission #{submission.Id} given up after {attempt} attempts: {error.Code} — {error.Detail}") { Cause = error.Cause },
            Context(submission, submission.UserId, language),
            cancellationToken);
        await ShowAsync(submission, cards.Failed(submission, incident.UserMessage, language), null, submission.CardMessageId, language, cancellationToken);
    }

    /// <summary>One prepared document changed by a correction: warnings recomputed, the card redrawn in place.</summary>
    private async Task<string?> CorrectAsync(long submissionId, UserInfo actor, int? cardMessageId, Func<PreparedSubmission, PreparedSubmission?> change, CancellationToken cancellationToken)
    {
        Submission? submission = await OwnAsync(submissionId, actor, cancellationToken);
        if (submission?.Prepared is not { HasItems: true } prepared || submission.Status != SubmissionStatuses.NeedsConfirmation)
        {
            return texts.Resolve("callback.expired", actor.Language);
        }

        PreparedSubmission? changed = change(prepared);
        if (changed is null)
        {
            return texts.Resolve("expenses.toast.not_applied", actor.Language);
        }

        bool duplicate = await receiptIndex.HasSimilarAsync(submission.ObjectId, changed.TotalKop, RecordStore.NormalizeVendor(changed.Vendor), changed.ExpenseDate, cancellationToken);
        changed = changed.WithWarnings(SubmissionDoubts.Evaluate(changed, Thresholds(submission), duplicate));
        if (!await submissions.SavePreparedAsync(submission.Id, changed, null, null, SubmissionStatuses.NeedsConfirmation, cancellationToken))
        {
            return texts.Resolve("callback.expired", actor.Language);
        }

        await ShowAsync(submission, cards.Confirmation(submission, changed, actor.Language), null, cardMessageId, actor.Language, cancellationToken);
        return null;
    }

    /// <summary>
    /// The submission, when it is this person's. A press on somebody else's — a forwarded keyboard, a forged payload —
    /// is a toast for them and a line for the monitoring group (SECURITY §3, part 24).
    /// </summary>
    internal async Task<Submission?> OwnAsync(long submissionId, UserInfo actor, CancellationToken cancellationToken)
    {
        Submission? submission = await submissions.FindAsync(submissionId, cancellationToken);
        if (submission is null)
        {
            return null;
        }

        if (submission.UserId != actor.Id)
        {
            await incidents.RecordAsync(
                new AppError(CoreEvents.CallbackRefused, ErrorLevel.Notice, $"submission #{submission.Id} of user {submission.UserId} pressed by user {actor.Id}"),
                Context(submission, actor.Id),
                cancellationToken);
            return null;
        }

        return submission;
    }

    /// <summary>
    /// A card drawn or redrawn: through the notifier when it is the platform's message to send, directly when it is the
    /// answer to the person's own press on the card (NOTIFICATIONS §6). When the card cannot be edited any more the
    /// notifier sends it anew.
    /// </summary>
    private async Task ShowAsync(Submission submission, FlowResult result, IReadOnlyList<IReadOnlyList<ScreenButton>>? inline, int? cardMessageId, string language, CancellationToken cancellationToken)
    {
        NotifySubject subject = ExpenseCards.Subject(submission, texts, language);
        if (inline is not null && cardMessageId is { } card && bots.Find(submission.BotId) is { } bot)
        {
            Screen screen = statuses.Result(subject, result, language) with { Inline = inline };
            SendResult edited = await sender.EditAsync(bot, submission.ChatId, card, renderer.Render(screen, language), cancellationToken);
            if (edited.IsSent)
            {
                return;
            }
        }

        await notify.ResultAsync(subject, result, cardMessageId, cancellationToken);
    }

    private IReadOnlyList<IReadOnlyList<ScreenButton>> Menu(Submission submission, string language) =>
    [
        [Button("expenses.btn.amount", ExpensesCallbacks.Amount(submission.Id), language), Button("expenses.btn.name", ExpensesCallbacks.Name(submission.Id), language)],
        [Button("expenses.btn.date", ExpensesCallbacks.Date(submission.Id), language), Button("expenses.btn.currency", ExpensesCallbacks.Currency(submission.Id), language)],
        submission.IsPhoto
            ? [Button("expenses.btn.photo", ExpensesCallbacks.Photo(submission.Id), language), Button("expenses.btn.back", ExpensesCallbacks.Card(submission.Id), language)]
            : [Button("expenses.btn.back", ExpensesCallbacks.Card(submission.Id), language)],
    ];

    private List<IReadOnlyList<ScreenButton>> Items(Submission submission, PreparedSubmission prepared, Func<long, int, string> data, string language)
    {
        List<IReadOnlyList<ScreenButton>> rows = [];
        for (int index = 0; index < prepared.Items.Count && index < 8; index++)
        {
            string caption = $"{(index + 1).ToString(CultureInfo.InvariantCulture)}) {Shorten(prepared.Items[index].Name)}";
            rows.Add([new ScreenButton(caption, data(submission.Id, index))]);
        }

        rows.Add([Button("expenses.btn.back", ExpensesCallbacks.Fix(submission.Id), language)]);
        return rows;
    }

    /// <summary>The inline keypad (UI_KIT §4 <c>NumberKeypad</c>): the state is the payload, so nothing is remembered between presses.</summary>
    private IReadOnlyList<IReadOnlyList<ScreenButton>> Keypad(Submission submission, int item, string digits, string language)
    {
        ScreenButton Digit(char digit) => new(digit.ToString(), digits.Length < ExpensesCallbacks.MaximumKeypadLength ? ExpensesCallbacks.Key(submission.Id, item, digits + digit) : ExpensesCallbacks.Key(submission.Id, item, digits));
        string trimmed = digits.Length > 0 ? digits[..^1] : digits;
        return
        [
            [Digit('1'), Digit('2'), Digit('3')],
            [Digit('4'), Digit('5'), Digit('6')],
            [Digit('7'), Digit('8'), Digit('9')],
            [
                new ScreenButton(",", ExpensesCallbacks.Key(submission.Id, item, digits.Contains('p', StringComparison.Ordinal) || digits.Length == 0 || digits.Length >= ExpensesCallbacks.MaximumKeypadLength ? digits : digits + "p")),
                Digit('0'),
                new ScreenButton("⌫", ExpensesCallbacks.Key(submission.Id, item, trimmed)),
            ],
            [
                Button("expenses.btn.back", ExpensesCallbacks.Fix(submission.Id), language),
                new ScreenButton(texts.Resolve("expenses.btn.ok", language), ExpensesCallbacks.SetAmount(submission.Id, item, digits)),
            ],
        ];
    }

    private IReadOnlyList<IReadOnlyList<ScreenButton>> Currencies(Submission submission, string language) =>
    [
        [.. Currencies().Select(code => new ScreenButton(code, ExpensesCallbacks.SetCurrency(submission.Id, code)))],
        [Button("expenses.btn.back", ExpensesCallbacks.Fix(submission.Id), language)],
    ];

    private ScreenButton Button(string key, string data, string language) => new(texts.Resolve(key, language), data);

    private static string Shorten(string name) => name.Length <= 28 ? name : name[..27] + "…";

    private DoubtThresholds Thresholds(Submission submission) =>
        new(
            (double)settings.Resolve<decimal>("expenses.auto_write_confidence", submission.UserId, submission.ObjectId),
            (double)settings.Resolve<decimal>("expenses.confirmation_margin", submission.UserId, submission.ObjectId),
            settings.Resolve<long>("expenses.confirm_above_amount_kop", submission.UserId, submission.ObjectId),
            (double)settings.Resolve<decimal>("expenses.total_mismatch_percent", submission.UserId, submission.ObjectId));

    private static IncidentContext Context(Submission submission, long? actorUserId, string language = Languages.Default) =>
        new(
            ModuleCodes.Expenses,
            language,
            submission.CorrelationId,
            submission.BotId,
            null,
            actorUserId ?? submission.UserId,
            submission.ObjectId,
            "submission",
            submission.Id);

    private static AuditRecord Audit(string action, Submission submission, long actorUserId, IEnumerable<long>? recordIds = null) =>
        new(
            action,
            "expenses.submissions",
            submission.Id.ToString(CultureInfo.InvariantCulture),
            actorUserId,
            null,
            ModuleCodes.Expenses,
            submission.ObjectId,
            recordIds is null ? null : new Dictionary<string, string?>(StringComparer.Ordinal) { ["records"] = string.Join(",", recordIds) },
            submission.CorrelationId);

    private sealed record JobPayload(long Id);

    [LoggerMessage(Level = LogLevel.Information, Message = "Submission {SubmissionId}: Telegram message {MessageId} was handed in twice; the first row stands")]
    private static partial void LogDuplicateMessage(ILogger logger, long submissionId, int messageId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Submission {SubmissionId}: closed by the person while the model was reading it; the result is dropped")]
    private static partial void LogClosedMeanwhile(ILogger logger, long submissionId);
}
