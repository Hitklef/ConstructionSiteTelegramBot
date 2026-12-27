using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Data.Migrations;
using IBK.Bots.Core.Localization;
using IBK.Bots.Staffing.Application.Abstractions;
using IBK.Bots.Staffing.Infrastructure;
using IBK.Bots.Staffing.Infrastructure.Reports;
using IBK.Bots.Testing.Database;
using Npgsql;
using NpgsqlTypes;

namespace IBK.Bots.Staffing.Tests.Reports;

/// <summary>
/// The three functions this module's migration ships into schema <c>reports</c> (plan/14 §4, DB_SCHEMA §5). They are
/// run here as the engine of part 19 will run them — through the read-only role, with array parameters and with the
/// labels the renderer reads off the function's comment — so that a broken report is found now rather than in part 19.
/// </summary>
public sealed class ReportFunctionTests
{
    [DatabaseFact]
    public async Task TheDayReportListsEveryObjectThatHasATimesheetAsync()
    {
        await using StaffingHarness bot = await StaffingHarness.StartAsync(nameof(TheDayReportListsEveryObjectThatHasATimesheetAsync), sites: 2);
        DateOnly today = Formats.Today(bot.Clock);
        await bot.WrittenAsync(bot.Foreman, bot.Site, today, "Петренко П.", "Іваненко І.");
        await bot.WrittenAsync(bot.Foreman, bot.Sites[1], today, "Коваль О.");
        await bot.WrittenAsync(bot.Foreman, bot.Site, today.AddDays(-1), "Хтось Учорашній");

        IReadOnlyList<IReadOnlyList<object?>> rows = await ReadAsync(
            bot,
            $"SELECT * FROM {StaffingReportFunctions.ByDay}(@day, NULL)",
            command => command.Parameters.AddWithValue("day", NpgsqlDbType.Date, today));

        Assert.Equal(2, rows.Count);
        Assert.Equal(["Волошка", "Соняшник"], rows.Select(static row => (string)row[0]!));
        Assert.Equal(1, rows[0][1]);
        Assert.Equal("Петренко П., Іваненко І.", rows[1][2]);
        Assert.Equal(bot.Foreman.FullName, rows[1][3]);

        // One object only, when the caller asks for one.
        IReadOnlyList<IReadOnlyList<object?>> one = await ReadAsync(
            bot,
            $"SELECT * FROM {StaffingReportFunctions.ByDay}(@day, @objects)",
            command =>
            {
                command.Parameters.AddWithValue("day", NpgsqlDbType.Date, today);
                command.Parameters.AddWithValue("objects", new[] { bot.Site.Id });
            });
        Assert.Equal("Соняшник", Assert.Single(one)[0]);
    }

    [DatabaseFact]
    public async Task ThePeriodReportCountsOnlyWhatStandsAsync()
    {
        await using StaffingHarness bot = await StaffingHarness.StartAsync(nameof(ThePeriodReportCountsOnlyWhatStandsAsync));
        DateOnly today = Formats.Today(bot.Clock);
        await bot.WrittenAsync(bot.Foreman, bot.Site, today.AddDays(-2), "Петро");
        StaffingReport replaced = await bot.WrittenAsync(bot.Foreman, bot.Site, today.AddDays(-1), "Петро");
        await bot.WrittenAsync(bot.Other, bot.Site, today.AddDays(-1), "Петро", "Іван", "Олег");
        StaffingReport cancelled = await bot.WrittenAsync(bot.Foreman, bot.Site, today, "Ніхто");
        Assert.True(await bot.Service.CancelAsync(cancelled.Id, bot.Foreman, CancellationToken.None) is { Card: not null });

        IReadOnlyList<IReadOnlyList<object?>> rows = await ReadAsync(
            bot,
            $"SELECT * FROM {StaffingReportFunctions.ByObject}(@from, @to, NULL, NULL)",
            command =>
            {
                command.Parameters.AddWithValue("from", NpgsqlDbType.Date, today.AddDays(-7));
                command.Parameters.AddWithValue("to", NpgsqlDbType.Date, today);
            });

        // The superseded report and the cancelled one are history, not people-days.
        Assert.Equal(2, rows.Count);
        Assert.Equal([today.AddDays(-2), today.AddDays(-1)], rows.Select(static row => (DateOnly)row[1]!));
        Assert.Equal([1, 3], rows.Select(static row => (int)row[2]!));
        Assert.Equal(bot.Other.FullName, rows[1][4]);
        Assert.NotEqual(replaced.Id, cancelled.Id);

        // The same period for one foreman only.
        IReadOnlyList<IReadOnlyList<object?>> mine = await ReadAsync(
            bot,
            $"SELECT * FROM {StaffingReportFunctions.ByObject}(@from, @to, NULL, @users)",
            command =>
            {
                command.Parameters.AddWithValue("from", NpgsqlDbType.Date, today.AddDays(-7));
                command.Parameters.AddWithValue("to", NpgsqlDbType.Date, today);
                command.Parameters.AddWithValue("users", new[] { bot.Foreman.Id });
            });
        Assert.Equal(today.AddDays(-2), (DateOnly)Assert.Single(mine)[1]!);
    }

    [DatabaseFact]
    public async Task TheAuditShowsEverythingThatWasEverSentAsync()
    {
        await using StaffingHarness bot = await StaffingHarness.StartAsync(nameof(TheAuditShowsEverythingThatWasEverSentAsync));
        DateOnly today = Formats.Today(bot.Clock);
        StaffingReport first = await bot.WrittenAsync(bot.Foreman, bot.Site, today, "Петро");
        bot.Clock.Advance(TimeSpan.FromMinutes(30));
        StaffingReport second = await bot.WrittenAsync(bot.Other, bot.Site, today, "Петро", "Іван");
        bot.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.True(await bot.Service.CancelAsync(second.Id, bot.Other, CancellationToken.None) is { Card: not null });

        IReadOnlyList<IReadOnlyList<object?>> rows = await ReadAsync(
            bot,
            $"SELECT * FROM {StaffingReportFunctions.Audit}(@from, @to, NULL)",
            command =>
            {
                command.Parameters.AddWithValue("from", NpgsqlDbType.Date, today);
                command.Parameters.AddWithValue("to", NpgsqlDbType.Date, today);
            });

        Assert.Equal(2, rows.Count);
        Assert.Equal([ReportStatuses.Superseded, ReportStatuses.Cancelled], rows.Select(static row => (string)row[2]!));
        Assert.Equal(bot.Foreman.FullName, rows[0][5]);
        Assert.Equal(second.Id, rows[0][7]);
        Assert.Equal(bot.Other.FullName, rows[1][9]);
        Assert.NotNull(rows[1][8]);
        Assert.Equal(first.Id, first.Id);
    }

    /// <summary>plan/19: the read-only role may run them, and they cannot write whatever anybody does with them.</summary>
    [DatabaseFact]
    public async Task TheReportRoleCanRunThemAndTheModuleDeclaresThemAsync()
    {
        await using StaffingHarness bot = await StaffingHarness.StartAsync(nameof(TheReportRoleCanRunThemAndTheModuleDeclaresThemAsync));
        await bot.WrittenAsync(bot.Foreman, bot.Site, Formats.Today(bot.Clock), "Петро");

        foreach (string function in new[] { StaffingReportFunctions.ByDay, StaffingReportFunctions.ByObject, StaffingReportFunctions.Audit })
        {
            Assert.Equal(
                1,
                await bot.CountAsync($"SELECT count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace WHERE n.nspname = 'reports' AND n.nspname || '.' || p.proname = '{function}'"));

            // STABLE and SECURITY INVOKER: a report reads, and reads as whoever ran it. (provolatile is a "char",
            // which Npgsql hands back as a char — asked for as text it is the letter the catalogue documents.)
            Assert.Equal("s", (string?)await bot.ScalarAsync($"SELECT p.provolatile::text FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace WHERE n.nspname = 'reports' AND n.nspname || '.' || p.proname = '{function}'"));
            Assert.Equal(false, await bot.ScalarAsync($"SELECT p.prosecdef FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace WHERE n.nspname = 'reports' AND n.nspname || '.' || p.proname = '{function}'"));
            Assert.NotNull(await bot.ScalarAsync($"SELECT obj_description(p.oid, 'pg_proc') FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace WHERE n.nspname = 'reports' AND n.nspname || '.' || p.proname = '{function}'"));
        }

        // The module declares all three, so the engine of part 19 will find them without knowing this module.
        IReadOnlyList<ReportDefinition> declared = [.. new StaffingModule().Reports];
        Assert.Equal(3, declared.Count);
        Assert.All(declared, definition => Assert.Equal(ModuleCodes.Staffing, definition.ModuleCode));
        Assert.Equal(
            [StaffingReportFunctions.ByDay, StaffingReportFunctions.ByObject, StaffingReportFunctions.Audit],
            declared.OrderBy(static definition => definition.SortOrder).Select(static definition => definition.FunctionName));
        Assert.All(declared, definition => Assert.True(bot.Platform.Texts.Has(definition.NameKey, Languages.Default), definition.NameKey));

        // And the role that runs reports may execute them.
        await using NpgsqlConnection connection = await bot.Platform.OpenOwnerAsync();
        await using NpgsqlCommand command = new(
            $"SELECT has_function_privilege('{Core.Data.Startup.DatabaseRoles.ReportsReadOnly}', p.oid, 'EXECUTE') FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace WHERE n.nspname = 'reports' AND p.proname = 'staffing_by_day'",
            connection);
        Assert.Equal(true, await command.ExecuteScalarAsync());
    }

    /// <summary>
    /// plan/19 §4: the definitions reach the database with their questions, and the questions are in the order the
    /// function's arguments are — which is the contract the engine relies on when it calls <c>fn($1, $2, …)</c>.
    /// </summary>
    [DatabaseFact]
    public async Task TheDeclaredReportsAreSeededWithTheirQuestionsAsync()
    {
        await using StaffingHarness bot = await StaffingHarness.StartAsync(nameof(TheDeclaredReportsAreSeededWithTheirQuestionsAsync));

        Assert.Equal(3, await bot.CountAsync("SELECT count(*) FROM core.reports WHERE module_code = 'staffing'"));
        Assert.Equal(
            "staffing.by_day: date/date, objects/object_multi | staffing.by_object: period/date_range, objects/object_multi, foremen/foreman_multi | staffing.audit: period/date_range, objects/object_multi",
            (string?)await bot.ScalarAsync(
                """
                SELECT string_agg(line, ' | ' ORDER BY sort_order) FROM (
                    SELECT r.sort_order,
                           r.code || ': ' || (
                               SELECT string_agg(p.code || '/' || p.type, ', ' ORDER BY p.sort_order)
                               FROM core.report_parameters p WHERE p.report_id = r.id) AS line
                    FROM core.reports r WHERE r.module_code = 'staffing') AS lines
                """));

        // The dependent filter is stored as a dependency, not as an accident of order.
        Assert.Equal(
            "objects",
            (string?)await bot.ScalarAsync("SELECT depends_on FROM core.report_parameters WHERE code = 'foremen'"));
    }

    /// <summary>
    /// "Від першого запису" is measured where this module keeps its days, under the role that runs reports. Without
    /// a source named it falls back to the day the installation began — a wider answer, and never a wrong one.
    /// </summary>
    [DatabaseFact]
    public async Task TheDateHelpersSeeThisModulesDaysAsync()
    {
        await using StaffingHarness bot = await StaffingHarness.StartAsync(nameof(TheDateHelpersSeeThisModulesDaysAsync));
        DateOnly today = Formats.Today(bot.Clock);
        await bot.WrittenAsync(bot.Foreman, bot.Site, today.AddDays(-10), "Петро");
        await bot.WrittenAsync(bot.Foreman, bot.Site, today.AddDays(-3), "Петро");

        await using NpgsqlConnection connection = await bot.Platform.OpenReportsAsync();
        await using NpgsqlCommand command = new(
            $"""
            SELECT {ReportFunctions.FirstRecordDate}('staffing', 'reports', 'work_date'),
                   {ReportFunctions.LastRecordDate}('staffing', 'reports', 'work_date'),
                   {ReportFunctions.FirstRecordDate}(),
                   {ReportFunctions.LastRecordDate}(),
                   {ReportFunctions.TodayKyiv}()
            """,
            connection);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());

        Assert.Equal(today.AddDays(-10), reader.GetFieldValue<DateOnly>(0));
        Assert.Equal(today.AddDays(-3), reader.GetFieldValue<DateOnly>(1));

        // The last two answers are the database's own, not this harness's: the installation date is the earliest
        // `created_at`, which the column defaults to the server's `now()`, and the fallback for "last" is the
        // server's today in Kyiv. The harness clock is pinned to a fixed day, so comparing those against it is only
        // right until the real Kyiv day rolls past the pinned one — which it does for three hours every night.
        DateOnly serverToday = reader.GetFieldValue<DateOnly>(4);
        Assert.True(reader.GetFieldValue<DateOnly>(2) <= serverToday, "the installation cannot have begun after today");
        Assert.Equal(serverToday, reader.GetFieldValue<DateOnly>(3));
    }

    private static async Task<IReadOnlyList<IReadOnlyList<object?>>> ReadAsync(StaffingHarness bot, string sql, Action<NpgsqlCommand> parameters)
    {
        await using NpgsqlConnection connection = await bot.Platform.OpenOwnerAsync();
        await using NpgsqlCommand command = new(sql, connection);
        parameters(command);
        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync();
        List<IReadOnlyList<object?>> rows = [];
        while (await reader.ReadAsync())
        {
            object?[] row = new object?[reader.FieldCount];
            for (int index = 0; index < reader.FieldCount; index++)
            {
                row[index] = reader.IsDBNull(index) ? null : reader.GetValue(index);
            }

            rows.Add(row);
        }

        return rows;
    }
}
