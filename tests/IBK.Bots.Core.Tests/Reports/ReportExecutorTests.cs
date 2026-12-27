using System.Diagnostics;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Data.Migrations;
using IBK.Bots.Core.Localization;
using IBK.Bots.Testing.Database;
using Npgsql;

namespace IBK.Bots.Core.Tests.Reports;

/// <summary>
/// Running a report (plan/19 §4/§7). The interesting cases are not the ones that work: a function that tries to
/// write, one that never finishes, a comment that has fallen behind its function, and a result bigger than the
/// report is allowed to return.
/// </summary>
public sealed class ReportExecutorTests
{
    /// <summary>plan/19 §7: a report that tries to write fails, because the role it runs as cannot.</summary>
    [DatabaseFact]
    public async Task AReportThatTriesToWriteFailsAsync()
    {
        await using ReportsHarness bot = await ReportsHarness.StartAsync(nameof(AReportThatTriesToWriteFailsAsync));
        await ShipAsync(
            bot,
            """
            CREATE OR REPLACE FUNCTION reports.probe_writes()
            RETURNS TABLE (id bigint)
            LANGUAGE plpgsql
            VOLATILE
            SECURITY INVOKER
            AS $body$
            BEGIN
                UPDATE core.settings SET value = value;
                RETURN QUERY SELECT 1::bigint;
            END
            $body$;
            """);

        ReportResult result = await bot.Executor.RunAsync(Probe(bot, "reports.probe_writes"), new ReportAnswers(), "uk", CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Equal(ReportRunStatuses.Failed, result.Failure!.Status);
        Assert.Contains("read-only transaction", result.Failure.Detail ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The "is there anything?" probe is a courtesy before the run, not a second place for the report to fail: a
    /// function that raises answers "yes" to the probe and fails properly, with its run row and its reason, in the
    /// run itself. Until 2026-10-02 the exception from the probe went up through the wizard's last step instead.
    /// </summary>
    [DatabaseFact]
    public async Task AProbeThatFailsAnswersYesAndLeavesTheFailureToTheRunAsync()
    {
        await using ReportsHarness bot = await ReportsHarness.StartAsync(nameof(AProbeThatFailsAnswersYesAndLeavesTheFailureToTheRunAsync));
        await ShipAsync(
            bot,
            """
            CREATE OR REPLACE FUNCTION reports.probe_raises()
            RETURNS TABLE (id bigint)
            LANGUAGE plpgsql
            STABLE
            SECURITY INVOKER
            AS $body$
            BEGIN
                RAISE EXCEPTION 'the comment and the function disagree';
            END
            $body$;
            """);

        Assert.True(await bot.Executor.AnyAsync(Probe(bot, "reports.probe_raises"), new ReportAnswers(), CancellationToken.None));

        ReportResult result = await bot.Executor.RunAsync(Probe(bot, "reports.probe_raises"), new ReportAnswers(), "uk", CancellationToken.None);
        Assert.Equal(ReportRunStatuses.Failed, result.Failure!.Status);
        Assert.Contains("disagree", result.Failure.Detail ?? string.Empty, StringComparison.Ordinal);
    }

    /// <summary>plan/19 §7: one that never finishes is cancelled by the server, and says so as a timeout.</summary>
    [DatabaseFact]
    public async Task AReportThatNeverFinishesIsCancelledAsync()
    {
        await using ReportsHarness bot = await ReportsHarness.StartAsync(nameof(AReportThatNeverFinishesIsCancelledAsync));
        await ShipAsync(
            bot,
            """
            CREATE OR REPLACE FUNCTION reports.probe_slow()
            RETURNS TABLE (id bigint)
            LANGUAGE plpgsql
            STABLE
            SECURITY INVOKER
            AS $body$
            BEGIN
                PERFORM pg_sleep(30);
                RETURN QUERY SELECT 1::bigint;
            END
            $body$;
            """);

        Stopwatch watch = Stopwatch.StartNew();
        ReportResult result = await bot.Executor.RunAsync(Probe(bot, "reports.probe_slow"), new ReportAnswers(), "uk", CancellationToken.None);
        watch.Stop();

        Assert.Equal(ReportRunStatuses.Timeout, result.Failure!.Status);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"cancelled after {watch.Elapsed}");
    }

    /// <summary>
    /// The labels and the formats come from the function's own comment (DB_SCHEMA §5): a money column is written as
    /// money, added up under the table, and kept as a number for the spreadsheet.
    /// </summary>
    [DatabaseFact]
    public async Task TheCommentDecidesTheHeadersAndTheFormatsAsync()
    {
        await using ReportsHarness bot = await ReportsHarness.StartAsync(nameof(TheCommentDecidesTheHeadersAndTheFormatsAsync));
        await ShipAsync(
            bot,
            """
            CREATE OR REPLACE FUNCTION reports.probe_money()
            RETURNS TABLE (vendor text, amount_kop bigint, paid_on date, share numeric)
            LANGUAGE sql
            STABLE
            SECURITY INVOKER
            AS $body$
                SELECT 'Будпостач'::text, 123456::bigint, DATE '2026-09-11', 0.25::numeric
                UNION ALL
                SELECT 'Метизи'::text, 7844::bigint, DATE '2026-09-12', 0.5::numeric
            $body$;
            """,
            """
            COMMENT ON FUNCTION reports.probe_money() IS
            '{"vendor":{"label":"Постачальник"},"amount_kop":{"label":"Сума","format":"money"},"share":{"label":"Частка","format":"percent"}}';
            """);

        ReportResult result = await bot.Executor.RunAsync(Probe(bot, "reports.probe_money"), new ReportAnswers(), "uk", CancellationToken.None);

        ReportTable table = result.Table!;
        Assert.Equal(["Постачальник", "Сума", "paid on", "Частка"], table.Columns.Select(static column => column.Label));
        Assert.Equal(
            [ReportColumnFormats.Text, ReportColumnFormats.Money, ReportColumnFormats.Date, ReportColumnFormats.Percent],
            table.Columns.Select(static column => column.Format));

        // Money: read as hryvnias, kept as a number, and added up.
        Assert.Equal(Formats.Money(123456, "uk"), table.Rows[0][1].Text);
        Assert.Equal(1234.56m, table.Rows[0][1].Value);
        Assert.Equal(Formats.Money(131300, "uk"), Assert.Single(table.Totals, total => total.Column.Name == "amount_kop").Total);

        Assert.Equal("11.09.2026", table.Rows[0][2].Text);
        Assert.Equal("25%", table.Rows[0][3].Text);
    }

    /// <summary>
    /// A result longer than the report allows is cut, and the fact that it was cut is known rather than guessed —
    /// the query asks for one row more than the limit.
    /// </summary>
    [DatabaseFact]
    public async Task ARowLimitCutsTheResultAndSaysSoAsync()
    {
        await using ReportsHarness bot = await ReportsHarness.StartAsync(nameof(ARowLimitCutsTheResultAndSaysSoAsync));
        await ShipAsync(
            bot,
            """
            CREATE OR REPLACE FUNCTION reports.probe_many()
            RETURNS TABLE (n integer)
            LANGUAGE sql
            STABLE
            SECURITY INVOKER
            AS $body$ SELECT generate_series(1, 50)::integer $body$;
            """);

        ReportResult cut = await bot.Executor.RunAsync(Probe(bot, "reports.probe_many", rowLimit: 10), new ReportAnswers(), "uk", CancellationToken.None);
        Assert.True(cut.Table!.Truncated);
        Assert.Equal(10, cut.Table.Rows.Count);

        ReportResult whole = await bot.Executor.RunAsync(Probe(bot, "reports.probe_many", rowLimit: 500), new ReportAnswers(), "uk", CancellationToken.None);
        Assert.False(whole.Table!.Truncated);
        Assert.Equal(50, whole.Table.Rows.Count);
    }

    /// <summary>A report with no rows is an answer, not a failure — and the check that says so is one cheap query.</summary>
    [DatabaseFact]
    public async Task NoRowsIsAnAnswerAsync()
    {
        await using ReportsHarness bot = await ReportsHarness.StartAsync(nameof(NoRowsIsAnAnswerAsync));
        ReportInfo report = await bot.ReportAsync("core_drafts");

        Assert.False(await bot.Executor.AnyAsync(report, new ReportAnswers(), CancellationToken.None));
        ReportResult result = await bot.Executor.RunAsync(report, new ReportAnswers(), "uk", CancellationToken.None);
        Assert.Equal(ReportRunStatuses.Empty, result.Failure!.Status);
    }

    /// <summary>
    /// "Від першого запису" is measured where the definition says, and where it says nothing it is the day the
    /// installation began — a wider bound and never a wrong one.
    /// </summary>
    [DatabaseFact]
    public async Task TheDateBoundsComeFromTheDefinitionOrFromTheInstallationAsync()
    {
        await using ReportsHarness bot = await ReportsHarness.StartAsync(nameof(TheDateBoundsComeFromTheDefinitionOrFromTheInstallationAsync));
        DateOnly today = Formats.Today(bot.Clock);
        await bot.LogAsync("expenses", "expenses.written", today.AddDays(-40), bot.Foreman, bot.Site);

        ReportInfo report = await bot.ReportAsync("core_records_by_day");
        ReportParameter period = report.Parameters.Single(static parameter => parameter.Code == "period");

        // Both ends are the log's own: one row forty days old is the first record and the last one.
        (DateOnly first, DateOnly last) = await bot.Executor.BoundsAsync(period, CancellationToken.None);
        Assert.Equal(today.AddDays(-40), first);
        Assert.Equal(today.AddDays(-40), last);

        // With no source named, both ends are the database's own answer and not this harness's: the installation
        // date is the earliest `created_at`, a column that defaults to the server's `now()`, and "last" falls back
        // to the server's today in Kyiv. The harness clock is pinned to a fixed day, so these are compared against
        // the day the database is having — otherwise they fail for the three hours each night when Kyiv has rolled
        // over and the pinned day has not.
        DateOnly serverToday = await TodayInKyivAsync(bot);
        (DateOnly fallback, DateOnly latest) = await bot.Executor.BoundsAsync(
            new ReportParameter { Code = "period", Type = ReportParameterTypes.DateRange },
            CancellationToken.None);
        Assert.True(fallback <= serverToday);
        Assert.Equal(serverToday, latest);
    }

    /// <summary>
    /// The two service reports read <c>core.app_log.level</c> on the scale the column is written in — Serilog's, where
    /// Information is 2 and Error is 4 — and the incident report keeps the record itself even when it carries no
    /// correlation id. Until 2026-10-02 both compared on the platform's own scale: «Записи за днями» counted zero
    /// records for every day, and the incident report lost a record without a correlation to its own join.
    /// </summary>
    [DatabaseFact]
    public async Task TheServiceReportsReadTheLevelAsTheLogWritesItAsync()
    {
        await using ReportsHarness bot = await ReportsHarness.StartAsync(nameof(TheServiceReportsReadTheLevelAsTheLogWritesItAsync));
        DateOnly today = Formats.Today(bot.Clock);
        Guid thread = Guid.NewGuid();
        // What the log really holds for a working day: two records at Information, one at Warning, one at Error.
        await bot.LogAsync("expenses", "expenses.written", today, bot.Foreman, bot.Site, level: 2, correlation: thread);
        await bot.LogAsync("expenses", "expenses.written", today, bot.Foreman, bot.Site, level: 2);
        await bot.LogAsync("expenses", "expenses.refused", today, bot.Foreman, bot.Site, level: 3);
        long failed = await bot.LogAsync("expenses", "expenses.failed", today, bot.Foreman, bot.Site, level: 4, correlation: thread);

        ReportInfo byDay = await bot.ReportAsync("core_records_by_day");
        ReportAnswers period = new();
        period.SetRange("period", today, today);
        ReportTable days = (await bot.Executor.RunAsync(byDay, period, "uk", CancellationToken.None)).Table!;

        IReadOnlyList<ReportCell> row = Assert.Single(days.Rows);
        Assert.Equal("expenses", row[1].Text);
        Assert.Equal(2, Convert.ToInt32(row[2].Value, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(1, Convert.ToInt32(row[5].Value, System.Globalization.CultureInfo.InvariantCulture));

        // The incident: its own line and the one that shares its correlation, each with the level's name.
        ReportInfo incident = await bot.ReportAsync("core_incident");
        ReportAnswers which = new();
        which.SetText("code", IncidentCode.For("expenses", failed));
        ReportTable lines = (await bot.Executor.RunAsync(incident, which, "uk", CancellationToken.None)).Table!;

        Assert.Equal(2, lines.Rows.Count);
        Assert.Equal(["Info", "Error"], lines.Rows.Select(static line => line[1].Text).ToArray());

        // A record without a correlation id is still a report of one line, not an empty answer.
        long lone = await bot.LogAsync("staffing", "staffing.failed", today, bot.Foreman, bot.Site, level: 4);
        await bot.ScalarAsync($"UPDATE core.app_log SET correlation_id = NULL WHERE id = {lone.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        which.SetText("code", IncidentCode.For("staffing", lone));
        ReportResult alone = await bot.Executor.RunAsync(incident, which, "uk", CancellationToken.None);
        Assert.True(alone.Ok, alone.Failure?.Status);
        Assert.Equal("Error", Assert.Single(alone.Table!.Rows)[1].Text);
    }

    /// <summary>The day the database is having, which is the only clock its own date helpers can be judged against.</summary>
    private static async Task<DateOnly> TodayInKyivAsync(ReportsHarness bot)
    {
        await using NpgsqlConnection connection = await bot.Platform.OpenReportsAsync();
        await using NpgsqlCommand command = new($"SELECT {ReportFunctions.TodayKyiv}()", connection);
        return (DateOnly)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>A definition pointing at a function that was shipped by hand, for the cases the real ones cannot make.</summary>
    private static ReportInfo Probe(ReportsHarness bot, string function, int rowLimit = 1000)
    {
        ArgumentNullException.ThrowIfNull(bot);
        return new ReportInfo(0, "probe", "core", "core.report.drafts", null, function, [], rowLimit, 1, []);
    }

    private static async Task ShipAsync(ReportsHarness bot, params string[] statements)
    {
        await using NpgsqlConnection connection = await bot.Platform.OpenOwnerAsync();
        foreach (string statement in statements)
        {
            await using NpgsqlCommand command = new(statement, connection);
            await command.ExecuteNonQueryAsync();
        }

        await using NpgsqlCommand grant = new("GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA reports TO ibk_reports_ro", connection);
        await grant.ExecuteNonQueryAsync();
    }
}
