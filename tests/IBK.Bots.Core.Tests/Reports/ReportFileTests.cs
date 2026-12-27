using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Jobs;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Reports;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace IBK.Bots.Core.Tests.Reports;

/// <summary>
/// 📄 PDF, 📊 Excel and 🔁 (plan/19 §4/§7). The renderers themselves are proved in
/// <c>IBK.Bots.Reporting.Tests</c>; what is proved here is everything around them — that a press queues work rather
/// than doing it, that the file that comes back is registered and remembered, that the second press costs nothing,
/// and that somebody else's report cannot be asked for at all.
/// </summary>
public sealed class ReportFileTests
{
    [DatabaseFact]
    public async Task APressQueuesTheRenderAndTheJobSendsTheDocumentAsync()
    {
        CountingRenderer renderer = new(ReportFileKinds.Pdf);
        await using ReportsHarness bot = await StartAsync(nameof(APressQueuesTheRenderAndTheJobSendsTheDocumentAsync), renderer);
        long runId = await RunAsync(bot);

        // The press queues the work and says so; nothing has been drawn yet.
        Assert.Equal(bot.Text("report.preparing"), await bot.TapAsync(ReportCallbacks.File(runId, ReportFileKinds.Pdf)));
        Assert.Equal(0, renderer.Calls);
        Assert.Equal(1, await bot.CountAsync($"SELECT count(*) FROM core.scheduled_jobs WHERE kind = '{JobKinds.ReportsRender}'"));

        await bot.RunQueuedAsync(JobKinds.ReportsRender);

        Assert.Equal(1, renderer.Calls);
        SentDocument sent = Assert.Single(bot.Documents);
        Assert.Equal(ReportsHarness.AdminAccount, sent.ChatId);
        Assert.EndsWith(".pdf", sent.Document.FileName, StringComparison.Ordinal);
        Assert.StartsWith(ReportCards.Sanitise(bot.Text("core.report.records_by_day")), sent.Document.FileName, StringComparison.Ordinal);
        Assert.Equal(CountingRenderer.Content, sent.Content);

        // The row remembers the file, and the file remembers Telegram's id — which is what the cache is made of.
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM core.report_runs WHERE pdf_file_id IS NOT NULL"));
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM core.files WHERE kind = 'report_pdf' AND tg_file_id IS NOT NULL"));
    }

    /// <summary>
    /// The second press of the same button on the same filters: the file Telegram already has, sent by its id. No
    /// job, no rendering, no second copy (plan/19 §7, third criterion).
    /// </summary>
    [DatabaseFact]
    public async Task TheSecondPressCostsNothingAsync()
    {
        CountingRenderer renderer = new(ReportFileKinds.Pdf);
        await using ReportsHarness bot = await StartAsync(nameof(TheSecondPressCostsNothingAsync), renderer);
        long runId = await RunAsync(bot);

        await bot.TapAsync(ReportCallbacks.File(runId, ReportFileKinds.Pdf));
        await bot.RunQueuedAsync(JobKinds.ReportsRender);
        Assert.Equal(1, renderer.Calls);

        Assert.Null(await bot.TapAsync(ReportCallbacks.File(runId, ReportFileKinds.Pdf)));

        Assert.Equal(1, renderer.Calls);
        Assert.Equal(2, bot.Documents.Count);
        Assert.NotNull(bot.Documents[1].Document.TelegramFileId);
        Assert.Empty(bot.Documents[1].Content);
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM core.files WHERE kind = 'report_pdf'"));
    }

    /// <summary>A format this process cannot make is said so, not waited for.</summary>
    [DatabaseFact]
    public async Task AFormatNobodyCanRenderIsSaidPlainlyAsync()
    {
        CountingRenderer renderer = new(ReportFileKinds.Pdf);
        await using ReportsHarness bot = await StartAsync(nameof(AFormatNobodyCanRenderIsSaidPlainlyAsync), renderer);
        long runId = await RunAsync(bot);

        await bot.TapAsync(ReportCallbacks.File(runId, ReportFileKinds.Xlsx));
        await bot.RunQueuedAsync(JobKinds.ReportsRender);

        Assert.Empty(bot.Documents);
        Assert.True(bot.Said(bot.Text("report.format_unavailable")), bot.Last);
    }

    /// <summary>🔁: the same filters, asked again now, with its own run row and its own buttons.</summary>
    [DatabaseFact]
    public async Task RepeatRunsItAgainWithTheSameFiltersAsync()
    {
        await using ReportsHarness bot = await StartAsync(nameof(RepeatRunsItAgainWithTheSameFiltersAsync), new CountingRenderer(ReportFileKinds.Pdf));
        long runId = await RunAsync(bot);

        // Something new happened since; 🔁 is about now, not about then.
        await bot.LogAsync("staffing", "staffing.submitted", Formats.Today(bot.Clock), bot.Foreman, bot.Site);
        Assert.Null(await bot.TapAsync(ReportCallbacks.Again(runId)));

        Assert.Equal(2, await bot.CountAsync("SELECT count(*) FROM core.report_runs WHERE status = 'done'"));
        Assert.True(bot.Said("staffing"), bot.Last);
        Assert.Equal(["📄 PDF", "📊 Excel", "🔁"], bot.Inline.Select(static button => button.Caption));

        // The second run carries exactly the answers of the first: that is what "з тими ж фільтрами" means.
        Assert.Equal(
            1,
            await bot.CountAsync("SELECT count(DISTINCT params::text) FROM core.report_runs WHERE status = 'done'"));
    }

    /// <summary>
    /// The file cache belongs to the run, not to the filters: 🔁 is a new answer about now, so 📄 after it renders
    /// again instead of sending the file of the run before. Until 2026-10-02 the cache was looked up by report and
    /// filters, and the person who pressed 🔁 to see what changed was sent the old PDF.
    /// </summary>
    [DatabaseFact]
    public async Task TheFileOfTheRunBeforeIsNotSentForTheRunAfterAsync()
    {
        CountingRenderer renderer = new(ReportFileKinds.Pdf);
        await using ReportsHarness bot = await StartAsync(nameof(TheFileOfTheRunBeforeIsNotSentForTheRunAfterAsync), renderer);
        long first = await RunAsync(bot);
        await bot.TapAsync(ReportCallbacks.File(first, ReportFileKinds.Pdf));
        await bot.RunQueuedAsync(JobKinds.ReportsRender);
        Assert.Equal(1, renderer.Calls);

        await bot.LogAsync("staffing", "staffing.submitted", Formats.Today(bot.Clock), bot.Foreman, bot.Site);
        Assert.Null(await bot.TapAsync(ReportCallbacks.Again(first)));
        long second = (long)(await bot.ScalarAsync("SELECT max(id) FROM core.report_runs WHERE status = 'done'"))!;
        Assert.NotEqual(first, second);

        Assert.Equal(bot.Text("report.preparing"), await bot.TapAsync(ReportCallbacks.File(second, ReportFileKinds.Pdf)));
        await bot.RunQueuedAsync(JobKinds.ReportsRender);

        Assert.Equal(2, renderer.Calls);
        Assert.Equal(2, await bot.CountAsync("SELECT count(*) FROM core.files WHERE kind = 'report_pdf'"));
        Assert.Equal(2, await bot.CountAsync("SELECT count(*) FROM core.report_runs WHERE pdf_file_id IS NOT NULL"));
    }

    /// <summary>
    /// A payload naming somebody else's run does nothing at all (SECURITY §3). A report is the one thing in this
    /// system that answers with another person's data if a button is believed.
    /// </summary>
    [DatabaseFact]
    public async Task SomebodyElsesRunIsRefusedAsync()
    {
        await using ReportsHarness bot = await StartAsync(nameof(SomebodyElsesRunIsRefusedAsync), new CountingRenderer(ReportFileKinds.Pdf));
        long runId = await RunAsync(bot);

        Assert.Equal(
            bot.Platform.Texts.Resolve("report.gone", bot.Office.Language),
            await bot.TapAsAsync(ReportCallbacks.File(runId, ReportFileKinds.Pdf), ReportsHarness.OfficeAccount));
        Assert.Equal(
            bot.Platform.Texts.Resolve("report.gone", bot.Foreman.Language),
            await bot.TapAsAsync(ReportCallbacks.Again(runId), ReportsHarness.ForemanAccount));

        Assert.Empty(bot.Documents);
        Assert.Equal(0, await bot.CountAsync($"SELECT count(*) FROM core.scheduled_jobs WHERE kind = '{JobKinds.ReportsRender}'"));

        // And a run that never existed is answered the same way — a forged payload learns nothing.
        Assert.Equal(bot.Text("report.gone"), await bot.TapAsync(ReportCallbacks.File(987_654, ReportFileKinds.Pdf)));
    }

    private static Task<ReportsHarness> StartAsync(string purpose, CountingRenderer renderer) =>
        ReportsHarness.StartAsync(
            purpose,
            services: services => services.TryAddEnumerable(ServiceDescriptor.Singleton<IReportRenderer>(renderer)));

    /// <summary>One finished run of the records report, and its id — what every test here starts from.</summary>
    private static async Task<long> RunAsync(ReportsHarness bot)
    {
        await bot.LogAsync("expenses", "expenses.written", Formats.Today(bot.Clock), bot.Foreman, bot.Site);

        await bot.OpenAsync();
        await bot.PressAsync("core.report.records_by_day");
        await bot.PressAsync("report.preset.month");
        await bot.PressAsync("report.all");
        await bot.PressAsync("report.all");
        await bot.PressAsync("report.run");

        return (long)(await bot.ScalarAsync("SELECT id FROM core.report_runs WHERE status = 'done' ORDER BY id DESC LIMIT 1"))!;
    }

    /// <summary>
    /// A renderer that counts how often it was asked. The two real ones live in another project and are proved
    /// there; what matters here is <em>whether</em> something was drawn, not what it looks like.
    /// </summary>
    private sealed class CountingRenderer(string kind) : IReportRenderer
    {
        public static byte[] Content { get; } = [0x25, 0x50, 0x44, 0x46, 0x2D];

        public int Calls { get; private set; }

        public string Kind => kind;

        public Task<byte[]> RenderAsync(ReportTable table, string language, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(Content);
        }
    }
}
