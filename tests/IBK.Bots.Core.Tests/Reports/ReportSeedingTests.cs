using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Data;
using IBK.Bots.Core.Data.DependencyInjection;
using IBK.Bots.Core.Data.Migrations;
using IBK.Bots.Core.Data.Seeding;
using IBK.Bots.Core.Modules;
using IBK.Bots.Core.Reports;
using IBK.Bots.Testing;
using IBK.Bots.Testing.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace IBK.Bots.Core.Tests.Reports;

/// <summary>
/// DB_SCHEMA §7 / plan/19 §4: what the seeder writes and — more to the point — what it leaves alone. A deployment
/// changes what a report <em>is</em>; an administrator decides whether it may be run. The two must not collide, and
/// the collision is the kind nobody notices until a report an administrator switched off starts answering again.
/// <para>
/// Each test seeds, changes the declaration and seeds again, which is what a deployment is. The seeder is built by
/// hand for each run because the catalogue is settled when the process starts: in production the second run is a
/// second process, and here it is a second <see cref="ReportCatalog"/>. Every query names the module under test,
/// because the platform's own three reports (<c>CoreReports</c>) are already in the table before a test begins.
/// </para>
/// </summary>
public sealed class ReportSeedingTests
{
    [DatabaseFact]
    public async Task TheDeclaredReportsAndTheirQuestionsAreWrittenAsync()
    {
        await using MasterDataHarness harness = await HarnessAsync(nameof(TheDeclaredReportsAndTheirQuestionsAreWrittenAsync));
        await SeedAsync(harness, [ByDay()]);

        await using NpgsqlConnection connection = await harness.OpenOwnerAsync();
        Assert.Equal(
            "staffing.by_day|staffing|reports.staffing_by_day|{office,admin}|1000|true",
            await ScalarAsync(
                connection,
                """
                SELECT code || '|' || module_code || '|' || function_name || '|' || allowed_roles::text || '|' || row_limit || '|' || is_active
                FROM core.reports WHERE module_code = 'staffing'
                """));

        Assert.Equal(
            "date:date:true:today:1:, objects:object_multi:false:all:2:",
            await ScalarAsync(
                connection,
                """
                SELECT string_agg(
                    p.code || ':' || p.type || ':' || p.required || ':' || coalesce(p.default_rule, '') || ':' || p.sort_order || ':' || coalesce(p.depends_on, ''),
                    ', ' ORDER BY p.sort_order)
                FROM core.report_parameters p
                JOIN core.reports r ON r.id = p.report_id AND r.module_code = 'staffing'
                """));
    }

    /// <summary>
    /// The one column the seeder reads and never writes. A report an administrator switched off in part 18 is still
    /// off after the next deployment — and everything else about it is still brought up to date.
    /// </summary>
    [DatabaseFact]
    public async Task AnAdministratorsSwitchSurvivesTheNextDeploymentAsync()
    {
        await using MasterDataHarness harness = await HarnessAsync(nameof(AnAdministratorsSwitchSurvivesTheNextDeploymentAsync));
        await SeedAsync(harness, [ByDay()]);

        await using (NpgsqlConnection administrator = await harness.OpenOwnerAsync())
        {
            await using NpgsqlCommand command = new("UPDATE core.reports SET is_active = false WHERE code = 'staffing.by_day'", administrator);
            await command.ExecuteNonQueryAsync();
        }

        await SeedAsync(harness, [ByDay(sortOrder: 7, roles: [RoleCodes.Admin])]);

        await using NpgsqlConnection connection = await harness.OpenOwnerAsync();
        Assert.Equal(
            "false|7|{admin}",
            await ScalarAsync(connection, "SELECT is_active || '|' || sort_order || '|' || allowed_roles::text FROM core.reports WHERE module_code = 'staffing'"));
    }

    /// <summary>
    /// The questions follow the code exactly, in both directions: a new one appears, a changed one is brought up to
    /// date, and one the code stopped asking is gone — a wizard that kept asking it would be asking for nothing.
    /// </summary>
    [DatabaseFact]
    public async Task AQuestionTheCodeStoppedAskingIsRemovedAsync()
    {
        await using MasterDataHarness harness = await HarnessAsync(nameof(AQuestionTheCodeStoppedAskingIsRemovedAsync));
        await SeedAsync(harness, [ByDay()]);

        await SeedAsync(
            harness,
            [
                new ReportDefinition
                {
                    Code = "staffing.by_day",
                    ModuleCode = ModuleCodes.Staffing,
                    NameKey = "staffing.report.by_day",
                    FunctionName = "reports.staffing_by_day",
                    Parameters =
                    [
                        new ReportParameter { Code = "date", Type = ReportParameterTypes.Date, DefaultRule = ReportDefaultRules.LastRecord, SortOrder = 1 },
                        new ReportParameter { Code = "kind", Type = ReportParameterTypes.Enum, SortOrder = 2, Options = [new ReportOption("all", "core.report.all")] },
                    ],
                },
            ]);

        await using NpgsqlConnection connection = await harness.OpenOwnerAsync();
        Assert.Equal(
            "date:last_record, kind:enum",
            await ScalarAsync(
                connection,
                """
                SELECT string_agg(p.code || ':' || coalesce(p.default_rule, p.type), ', ' ORDER BY p.sort_order)
                FROM core.report_parameters p
                JOIN core.reports r ON r.id = p.report_id AND r.module_code = 'staffing'
                """));

        Assert.Equal(
            "{\"source\": null, \"choices\": [{\"value\": \"all\", \"labelKey\": \"core.report.all\"}]}",
            await ScalarAsync(connection, "SELECT options::text FROM core.report_parameters WHERE code = 'kind'"));
    }

    /// <summary>Where a date default is measured is the module's own business, and it is stored beside the question.</summary>
    [DatabaseFact]
    public async Task ADateDefaultCarriesWhereItIsMeasuredAsync()
    {
        await using MasterDataHarness harness = await HarnessAsync(nameof(ADateDefaultCarriesWhereItIsMeasuredAsync));
        await SeedAsync(
            harness,
            [
                new ReportDefinition
                {
                    Code = "staffing.by_object",
                    ModuleCode = ModuleCodes.Staffing,
                    NameKey = "staffing.report.by_object",
                    FunctionName = "reports.staffing_by_object",
                    Parameters =
                    [
                        new ReportParameter
                        {
                            Code = "period",
                            Type = ReportParameterTypes.DateRange,
                            DefaultRule = ReportDefaultRules.FirstRecord,
                            SortOrder = 1,
                            Source = new ReportDateSource("staffing", "reports", "work_date"),
                        },
                    ],
                },
            ]);

        await using NpgsqlConnection connection = await harness.OpenOwnerAsync();
        Assert.Equal(
            "staffing|reports|work_date",
            await ScalarAsync(
                connection,
                """
                SELECT (p.options -> 'source' ->> 'schema') || '|' || (p.options -> 'source' ->> 'table') || '|' || (p.options -> 'source' ->> 'column')
                FROM core.report_parameters p
                JOIN core.reports r ON r.id = p.report_id AND r.module_code = 'staffing'
                WHERE p.code = 'period'
                """));
    }

    /// <summary>
    /// A report nobody declares any more is left exactly as it is. This process may be one of several, each started
    /// with its own modules, and a deployment that quietly deactivated another bot's reports would be a fault nobody
    /// could explain from the outside.
    /// </summary>
    [DatabaseFact]
    public async Task AReportNobodyDeclaresAnyMoreIsLeftAloneAsync()
    {
        await using MasterDataHarness harness = await HarnessAsync(nameof(AReportNobodyDeclaresAnyMoreIsLeftAloneAsync));
        await SeedAsync(harness, [ByDay()]);
        await SeedAsync(harness, []);

        await using NpgsqlConnection connection = await harness.OpenOwnerAsync();
        Assert.Equal(
            "staffing.by_day|true",
            await ScalarAsync(connection, "SELECT code || '|' || is_active FROM core.reports WHERE module_code = 'staffing'"));
        Assert.Equal(
            "2",
            await ScalarAsync(
                connection,
                """
                SELECT count(*)::text FROM core.report_parameters p
                JOIN core.reports r ON r.id = p.report_id AND r.module_code = 'staffing'
                """));
    }

    /// <summary>A definition is never removed by a deployment; SECURITY §2 says the same about the row.</summary>
    [DatabaseFact]
    public async Task AReportDefinitionCannotBeDeletedAsync()
    {
        await using MasterDataHarness harness = await HarnessAsync(nameof(AReportDefinitionCannotBeDeletedAsync));
        await SeedAsync(harness, [ByDay()]);

        await using NpgsqlConnection connection = await harness.OpenOwnerAsync();
        await using NpgsqlCommand command = new("DELETE FROM core.reports WHERE module_code = 'staffing'", connection);
        PostgresException error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
        Assert.Equal(ForbidDelete.SqlState, error.SqlState);
    }

    private static Task<MasterDataHarness> HarnessAsync(string purpose) =>
        MasterDataHarness.CreateAsync(purpose, modules: [new ReportingModule()]);

    /// <summary>One start of the process, with these reports declared.</summary>
    private static async Task SeedAsync(MasterDataHarness harness, IReadOnlyList<ReportDefinition> reports)
    {
        ReportCatalog catalog = new(harness.Services.GetRequiredService<ModuleRegistry>(), reports);
        ReportRegistry seeder = new(catalog, harness.Services.GetRequiredService<IClock>(), NullLogger<ReportRegistry>.Instance);
        await using OwnerSession session = new(harness.Services);
        await seeder.SeedAsync(session, CancellationToken.None);
    }

    private static async Task<string> ScalarAsync(NpgsqlConnection connection, string sql)
    {
        await using NpgsqlCommand command = new(sql, connection);
        return (await command.ExecuteScalarAsync())?.ToString() ?? string.Empty;
    }

    private static ReportDefinition ByDay(int sortOrder = 1, IReadOnlyList<string>? roles = null) => new()
    {
        Code = "staffing.by_day",
        ModuleCode = ModuleCodes.Staffing,
        NameKey = "staffing.report.by_day",
        FunctionName = "reports.staffing_by_day",
        AllowedRoles = roles ?? [RoleCodes.Office, RoleCodes.Admin],
        SortOrder = sortOrder,
        Parameters =
        [
            new ReportParameter { Code = "date", Type = ReportParameterTypes.Date, DefaultRule = ReportDefaultRules.Today, SortOrder = 1 },
            new ReportParameter { Code = "objects", Type = ReportParameterTypes.ObjectMulti, Required = false, DefaultRule = ReportDefaultRules.All, SortOrder = 2 },
        ],
    };

    /// <summary>What the migrator gives a seeder: the core context on the owner's connection, and nothing else.</summary>
    private sealed class OwnerSession : ISeedingSession, IAsyncDisposable
    {
        private readonly NpgsqlDataSource _owner;
        private readonly CoreDbContext _context;

        public OwnerSession(IServiceProvider services)
        {
            _owner = services.GetRequiredService<IDatabaseConnections>().CreateOwner();
            _context = CoreDataServiceCollectionExtensions.CreateOn<CoreDbContext>(services, _owner);
        }

        public TContext Context<TContext>()
            where TContext : DbContext =>
            _context as TContext ?? throw new NotSupportedException(typeof(TContext).Name);

        public async ValueTask DisposeAsync()
        {
            await _context.DisposeAsync();
            await _owner.DisposeAsync();
        }
    }

    /// <summary>The smallest module the registry accepts; its reports are declared by the test, one run at a time.</summary>
    private sealed class ReportingModule : IBotModule
    {
        public string Code => ModuleCodes.Staffing;

        public string CallbackPrefix => CallbackPrefixes.Staffing;

        public ModuleMenuEntry MenuEntry => new() { CaptionKey = ClarifyingFlow.Menu, EntryFlowCode = ClarifyingFlow.FlowCode, SortOrder = 2 };

        public void ConfigureServices(IServiceCollection services, IConfiguration section) =>
            services?.AddSingleton<IFlow, ClarifyingFlow>();
    }
}
