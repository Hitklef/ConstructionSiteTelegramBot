using IBK.Bots.Ai.Runtime;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Resilience;
using IBK.Bots.Expenses.Application.Abstractions;
using IBK.Bots.Expenses.Infrastructure;
using IBK.Bots.Expenses.Infrastructure.Flows;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit.Abstractions;

namespace IBK.Bots.Expenses.Tests.Flows;

/// <summary>
/// 📷 Фото (plan/13 §4, §7 (6)): the photo is downloaded through the transport, kept by the platform's files service
/// before any model sees it, read by the vision pipeline with the receipt profile, and handed to the receipt task; the
/// same photo a second time is refused before a byte is downloaded; a photo the pipeline rejects closes the submission
/// with a plain message and no incident. The golden receipt of part 11 is the photo.
/// </summary>
public sealed class ReceiptPhotoTests(ITestOutputHelper output)
{
    private static readonly string Receipt = Path.Combine(AppContext.BaseDirectory, "Assets", "receipt-sample.jpg");

    [DatabaseFact]
    public async Task AReceiptPhotoIsDownloadedKeptReadAndCardedAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(AReceiptPhotoIsDownloadedKeptReadAndCardedAsync));
        bot.Telegram.Serve("rcpt1", Receipt);
        bot.Model.Respond(ExpensesHarness.Receipt);

        await bot.ReceiptAsync("rcpt1", "фарба для фасаду");

        // The acknowledgement names a photo; the row remembers Telegram's ids; nothing was downloaded inside the update.
        Assert.Contains(bot.Messages, message => message.Contains(bot.Text("expenses.ack.photo"), StringComparison.Ordinal));
        Submission submission = await bot.LastSubmissionAsync();
        Assert.Equal(("photo", "rcpt1", "rcpt1", "фарба для фасаду"), (submission.Kind, submission.TgFileId, submission.TgFileUniqueId, submission.RawText));
        Assert.True(submission.IsPhoto);
        Assert.Equal(0, bot.Telegram.Downloads);

        // The job: one download, one file row for the submission, one call to the model with the caption and either the OCR text or the image itself.
        Assert.True(await bot.RunJobsAsync() >= 1, "no job ran");
        Assert.Equal(1, bot.Telegram.Downloads);
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM core.files WHERE module_code = 'expenses' AND subject_type = 'submission' AND tg_file_unique_id = 'rcpt1'"));
        submission = (await bot.Submissions.FindAsync(submission.Id))!;
        Assert.NotNull(submission.FileId);
        Assert.Equal(1, bot.Model.Calls);
        AiRunRequest request = bot.Model.Requests.Single();
        Assert.Contains("Caption: фарба для фасаду", request.Prompt, StringComparison.Ordinal);
        Assert.True(
            request.Prompt.Contains("OCR text:", StringComparison.Ordinal) || request.Attachments.Count > 0,
            "the model was given neither the OCR text nor the image");
        output.WriteLine(submission.OcrSummary ?? "(no OCR summary)");

        // The download is not left in the inbox: the files service has it (SECURITY §6 — nothing lingers outside the buffer).
        Assert.Empty(Directory.GetFiles(Path.Combine(Path.GetTempPath(), "ibk-expenses-inbox"), "rcpt1*"));

        // The card: vendor, the day on the receipt, the items and the printed total that matches them.
        Assert.Equal("needs_confirmation", submission.Status);
        Assert.Contains(bot.Text("expenses.card.check"), bot.Last, StringComparison.Ordinal);
        Assert.Contains("Епіцентр", bot.Last, StringComparison.Ordinal);
        Assert.Contains("17.09", bot.Last, StringComparison.Ordinal);
        Assert.Contains("Фарба біла 10 л", bot.Last, StringComparison.Ordinal);
        Assert.Empty(submission.Prepared!.Warnings);

        // ✅ writes and indexes the photo; the same photo again is refused at the step, before any download or row.
        await bot.PressAsync("expenses.btn.write");
        Assert.Equal(2, await bot.CountAsync("SELECT count(*) FROM expenses.records WHERE status = 'written'"));
        Assert.NotNull(await bot.Index.FindByPhotoAsync("rcpt1"));

        await bot.SendAsync(bot.Text("expenses.kind.photo"));
        await bot.PhotoAsync("rcpt1");
        Assert.Contains(bot.Text("expenses.photo.duplicate"), bot.Last, StringComparison.Ordinal);
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM expenses.submissions"));
        Assert.Equal(1, bot.Telegram.Downloads);

        // A second, similar receipt on the same day for the same vendor and amount is written with a warning, not refused.
        bot.Telegram.Serve("rcpt2", Receipt);
        bot.Model.Respond(ExpensesHarness.Receipt);
        await bot.PhotoAsync("rcpt2");
        await bot.RunJobsAsync();
        Submission similar = await bot.LastSubmissionAsync();
        Assert.NotEqual(submission.Id, similar.Id);
        Assert.Equal(["possible_duplicate"], similar.Prepared!.Warnings);
        Assert.Contains(bot.Text("expenses.warn.possible_duplicate"), bot.Last, StringComparison.Ordinal);
    }

    /// <summary>
    /// The same photo while its first submission is still open — sent twice in a hurry, or again while the card
    /// waits — is refused like a photo already written (the index knows only written ones; until 2026-10-02 the
    /// second copy became a second submission and a second model call).
    /// </summary>
    [DatabaseFact]
    public async Task TheSamePhotoWhileTheFirstIsStillOpenIsRefusedAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(TheSamePhotoWhileTheFirstIsStillOpenIsRefusedAsync));
        bot.Telegram.Serve("rcpt1", Receipt);
        await bot.ReceiptAsync("rcpt1");
        Assert.Equal("received", (await bot.LastSubmissionAsync()).Status);

        await bot.SendAsync(bot.Text("expenses.kind.photo"));
        await bot.PhotoAsync("rcpt1");

        Assert.Contains(bot.Text("expenses.photo.duplicate"), bot.Last, StringComparison.Ordinal);
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM expenses.submissions"));
    }

    /// <summary>
    /// An album is not a receipt: the dispatcher hands every page over as one update, and the step asks for one
    /// photo rather than reading the first page and losing the rest without a word (as it did until 2026-10-02).
    /// </summary>
    [DatabaseFact]
    public async Task AnAlbumIsAskedToBeOnePhotoAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(AnAlbumIsAskedToBeOnePhotoAsync));
        await bot.OpenAsync();
        await bot.SendAsync(bot.Text("expenses.kind.photo"));

        await bot.AlbumAsync("page1", "page2");

        Assert.Contains(bot.Text("expenses.photo.hint"), bot.Last, StringComparison.Ordinal);
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM expenses.submissions"));
        Assert.Equal(0, bot.Telegram.Downloads);
    }

    /// <summary>plan/13 §4: a photo the vision pipeline rejects is a closed submission and a plain message — no model call, no incident for a human.</summary>
    [DatabaseFact]
    public async Task ADarkPhotoIsRefusedWithoutAskingTheModelAsync()
    {
        if (!await ToolsAsync())
        {
            return;
        }

        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(ADarkPhotoIsRefusedWithoutAskingTheModelAsync));
        string dark = Path.Combine(bot.DataDirectory, "dark.jpg");
        ProcessRunner runner = new(NullLogger<ProcessRunner>.Instance);
        Assert.True((await runner.RunAsync(new ProcessRequest("convert", [Receipt, "-fill", "black", "-colorize", "95%", dark], TimeSpan.FromSeconds(30)), CancellationToken.None)).Succeeded);
        bot.Telegram.Serve("dark1", dark);

        await bot.ReceiptAsync("dark1");
        await bot.RunJobsAsync();

        Submission submission = await bot.LastSubmissionAsync();
        Assert.Equal(("unrecognized", VisionCodes.PhotoTooDark), (submission.Status, submission.FailureCode));
        Assert.NotNull(submission.FinishedAt);
        Assert.Equal(0, bot.Model.Calls);
        Assert.Contains(bot.Text("expenses.result.too_dark"), bot.Last, StringComparison.Ordinal);
        Assert.Contains(bot.Text("expenses.result.retake.next"), bot.Last, StringComparison.Ordinal);
        Assert.Single(bot.Platform.Monitoring.Messages, message => message.Definition.Code == ExpensesEvents.Unrecognized);
        Assert.DoesNotContain(bot.Platform.Monitoring.Messages, message => message.Definition.NeedsHuman && message.Definition.ModuleCode == "expenses");

        // The photo is still kept — the file service had it before the pipeline judged it.
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM core.files WHERE tg_file_unique_id = 'dark1'"));
    }

    /// <summary>📷 Інше фото on the card: the submission forgets the first photo and is read again from the new one.</summary>
    [DatabaseFact]
    public async Task AnotherPhotoReadsTheSubmissionAgainAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(AnotherPhotoReadsTheSubmissionAgainAsync));
        bot.Telegram.Serve("rcpt1", Receipt);
        bot.Telegram.Serve("rcpt2", Receipt);
        bot.Model.Respond(ExpensesHarness.Receipt);
        await bot.ReceiptAsync("rcpt1");
        await bot.RunJobsAsync();
        Submission submission = await bot.LastSubmissionAsync();
        Assert.Equal("needs_confirmation", submission.Status);

        // ✏️ → 📷 Інше фото → the photo flow over the record flow.
        await bot.PressAsync("expenses.btn.fix");
        Assert.Contains(bot.Text("expenses.btn.photo"), bot.Inline.Select(static button => button.Caption));
        Assert.Null(await bot.PressAsync("expenses.btn.photo"));
        Assert.Contains(bot.Text("expenses.fix_photo.what"), bot.Last, StringComparison.Ordinal);
        Assert.Equal(FixPhotoFlow.FlowCode, (await bot.Platform.Drafts.FindAsync(ExpensesHarness.Bot, bot.Platform.Bots.Require(ExpensesHarness.Bot), ExpensesHarness.Account, CancellationToken.None))!.FlowCode);

        bot.Model.Respond(ExpensesHarness.Receipt.Replace("\"vendor\":\"Епіцентр\"", "\"vendor\":\"Нова Лінія\"", StringComparison.Ordinal));
        await bot.PhotoAsync("rcpt2", "чіткіше");
        Assert.Contains(bot.Messages, message => message.Contains(bot.Text("expenses.fix_photo.accepted"), StringComparison.Ordinal));
        Assert.Contains(bot.Text("draft.resumed"), bot.Last, StringComparison.Ordinal);

        Submission replaced = (await bot.Submissions.FindAsync(submission.Id))!;
        Assert.Equal(("received", "rcpt2", "rcpt2", "чіткіше"), (replaced.Status, replaced.TgFileId, replaced.TgFileUniqueId, replaced.RawText));
        Assert.Null(replaced.FileId);

        Assert.True(await bot.RunJobsAsync() >= 1, "no job ran");
        Assert.Equal(2, bot.Model.Calls);
        Assert.Equal(2, bot.Telegram.Downloads);
        Submission read = (await bot.Submissions.FindAsync(submission.Id))!;
        Assert.Equal("needs_confirmation", read.Status);
        Assert.Equal("Нова Лінія", read.Prepared!.Vendor);
        Assert.Contains("Нова Лінія", bot.Last, StringComparison.Ordinal);
        Assert.Equal(2, await bot.CountAsync("SELECT count(*) FROM core.files WHERE subject_type = 'submission' AND subject_id = " + submission.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM expenses.submissions"));
    }

    /// <summary>The nightly purge forgets old index rows and nothing else (the one delete this module performs).</summary>
    [DatabaseFact]
    public async Task ThePurgeForgetsOldIndexRowsOnlyAsync()
    {
        await using ExpensesHarness bot = await ExpensesHarness.StartAsync(nameof(ThePurgeForgetsOldIndexRowsOnlyAsync));
        bot.Model.Respond(ExpensesHarness.TwoItems);
        await bot.TextAsync("цемент 2 мішки 480, цвяхи 120");
        await bot.RunJobsAsync();
        await bot.PressAsync("expenses.btn.write");
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM expenses.receipt_index"));

        Assert.Equal(0, await bot.Index.PurgeBeforeAsync(bot.Clock.UtcNow.AddDays(-60)));
        Assert.Equal(1, await bot.Index.PurgeBeforeAsync(bot.Clock.UtcNow.AddSeconds(1)));
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM expenses.receipt_index"));
        Assert.Equal(2, await bot.CountAsync("SELECT count(*) FROM expenses.records WHERE status = 'written'"));
    }

    private async Task<bool> ToolsAsync()
    {
        ProcessRunner runner = new(NullLogger<ProcessRunner>.Instance);
        bool tesseract = (await runner.RunAsync(new ProcessRequest("tesseract", ["--version"], TimeSpan.FromSeconds(20)), CancellationToken.None)).Succeeded;
        bool imageMagick = (await runner.RunAsync(new ProcessRequest("convert", ["-version"], TimeSpan.FromSeconds(20)), CancellationToken.None)).Succeeded;
        if (!tesseract || !imageMagick)
        {
            output.WriteLine($"tesseract={tesseract}, imagemagick={imageMagick}: the tools are not installed here; the rejected-photo check did not run.");
        }

        return tesseract && imageMagick;
    }
}
