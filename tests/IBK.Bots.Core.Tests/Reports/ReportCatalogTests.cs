using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Abstractions.Reports;
using IBK.Bots.Core.Modules;
using IBK.Bots.Core.Reports;

namespace IBK.Bots.Core.Tests.Reports;

/// <summary>
/// plan/19 §4: a report is a name, a function and a list of questions, and the catalogue is where the three are made
/// to agree before anybody presses ▶. Every test here is a mistake somebody will make writing a report definition in
/// part 22, and the thing being asserted is that the process says which report and which parameter — not that
/// PostgreSQL later says "function reports.foo(date) does not exist".
/// </summary>
public sealed class ReportCatalogTests
{
    /// <summary>A platform with no modules: every check below is about the definition itself.</summary>
    private static ModuleRegistry NoModules { get; } = new([], [], [], [], []);

    [Fact]
    public void AServiceReportOfCoresOwnIsAccepted()
    {
        ReportCatalog catalog = new(NoModules, [Report()]);

        ReportDefinition only = Assert.Single(catalog.All);
        Assert.Equal("core_drafts", only.Code);
        Assert.Same(only, catalog.Find("core_drafts"));
        Assert.Null(catalog.Find("nothing"));
    }

    [Fact]
    public void TwoReportsUnderOneCodeStopTheProcess()
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => new ReportCatalog(NoModules, [Report(), Report()]));

        Assert.Contains("core_drafts", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AReportOfAModuleThatIsNotRegisteredStopsTheProcess()
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => new ReportCatalog(NoModules, [Report(module: ModuleCodes.Staffing)]));

        Assert.Contains(ModuleCodes.Staffing, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("staffing.by_day")]
    [InlineData("public.anything")]
    [InlineData("by_day")]
    public void AFunctionOutsideTheReportsSchemaStopsTheProcess(string function)
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => new ReportCatalog(NoModules, [Report(function: function)]));

        Assert.Contains(ReportCatalog.FunctionSchema, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ARoleThisPlatformDoesNotHaveStopsTheProcess()
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(
            () => new ReportCatalog(NoModules, [Report(roles: ["accountant"])]));

        Assert.Contains("accountant", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AReportThatMayReturnNothingStopsTheProcess() =>
        Assert.Throws<InvalidOperationException>(() => new ReportCatalog(NoModules, [Report(rowLimit: 0)]));

    [Fact]
    public void AQuestionTheWizardCannotDrawStopsTheProcess()
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => new ReportCatalog(
            NoModules,
            [Report(parameters: [new ReportParameter { Code = "when", Type = "colour" }])]));

        Assert.Contains("colour", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ADefaultNothingResolvesStopsTheProcess()
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => new ReportCatalog(
            NoModules,
            [Report(parameters: [new ReportParameter { Code = "when", Type = ReportParameterTypes.Date, DefaultRule = "last_tuesday" }])]));

        Assert.Contains("last_tuesday", error.Message, StringComparison.Ordinal);
    }

    /// <summary>Options belong to one type and are required by it: both halves of that are a mistake worth catching.</summary>
    [Fact]
    public void OptionsBelongToAnEnumAndAnEnumNeedsThem()
    {
        Assert.Throws<InvalidOperationException>(() => new ReportCatalog(
            NoModules,
            [Report(parameters: [new ReportParameter { Code = "kind", Type = ReportParameterTypes.Enum }])]));

        Assert.Throws<InvalidOperationException>(() => new ReportCatalog(
            NoModules,
            [
                Report(parameters:
                [
                    new ReportParameter
                    {
                        Code = "when",
                        Type = ReportParameterTypes.Date,
                        Options = [new ReportOption("today", "report.today")],
                    },
                ]),
            ]));
    }

    [Fact]
    public void TheSameQuestionTwiceStopsTheProcess()
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => new ReportCatalog(
            NoModules,
            [
                Report(parameters:
                [
                    new ReportParameter { Code = "objects", Type = ReportParameterTypes.ObjectMulti, SortOrder = 1 },
                    new ReportParameter { Code = "objects", Type = ReportParameterTypes.ObjectMulti, SortOrder = 2 },
                ]),
            ]));

        Assert.Contains("objects", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Two questions of one kind under different codes: the wizard has one screen per kind and the engine's ◀️ cuts the
    /// path back to the first of them, so the catalogue refuses the report at the start (2026-10-02).
    /// </summary>
    [Fact]
    public void TwoQuestionsOfOneKindStopTheProcess()
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => new ReportCatalog(
            NoModules,
            [
                Report(parameters:
                [
                    new ReportParameter { Code = "period", Type = ReportParameterTypes.DateRange, SortOrder = 1 },
                    new ReportParameter { Code = "compared", Type = ReportParameterTypes.DateRange, SortOrder = 2 },
                ]),
            ]));

        Assert.Contains("compared", error.Message, StringComparison.Ordinal);
        Assert.Contains(ReportParameterTypes.DateRange, error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A filter may only narrow by an answer already given. Both ways of getting that wrong — naming a question that
    /// comes later, and naming one that does not exist — are the same mistake to the person debugging it.
    /// </summary>
    [Theory]
    [InlineData("objects")]
    [InlineData("nothing")]
    public void ADependencyThatPointsForwardStopsTheProcess(string dependency)
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => new ReportCatalog(
            NoModules,
            [
                Report(parameters:
                [
                    new ReportParameter { Code = "foremen", Type = ReportParameterTypes.ForemanMulti, SortOrder = 1, DependsOn = dependency },
                    new ReportParameter { Code = "objects", Type = ReportParameterTypes.ObjectMulti, SortOrder = 2 },
                ]),
            ]));

        Assert.Contains(dependency, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ADependencyOnAnEarlierQuestionIsFine()
    {
        ReportCatalog catalog = new(
            NoModules,
            [
                Report(parameters:
                [
                    new ReportParameter { Code = "objects", Type = ReportParameterTypes.ObjectMulti, SortOrder = 1 },
                    new ReportParameter { Code = "foremen", Type = ReportParameterTypes.ForemanMulti, SortOrder = 2, DependsOn = "objects" },
                ]),
            ]);

        Assert.Equal(2, Assert.Single(catalog.All).Parameters.Count);
    }

    /// <summary>What the reports menu shows: a report with no roles is everybody's, one with roles is theirs only.</summary>
    [Fact]
    public void TheMenuShowsWhatTheseRolesMayRun()
    {
        ReportCatalog catalog = new(
            NoModules,
            [
                Report("core_open", roles: []),
                Report("core_office", roles: [RoleCodes.Office]),
                Report("core_admin", roles: [RoleCodes.Admin]),
            ]);

        Assert.Equal(["core_admin", "core_open"], catalog.For([RoleCodes.Admin]).Select(static report => report.Code).Order(StringComparer.Ordinal));
        Assert.Equal(["core_office", "core_open"], catalog.For([RoleCodes.Office]).Select(static report => report.Code).Order(StringComparer.Ordinal));
        Assert.Equal(["core_open"], catalog.For([RoleCodes.Foreman]).Select(static report => report.Code));
    }

    /// <summary>A report of Core's own, valid, with one thing about it changed — what every test above starts from.</summary>
    private static ReportDefinition Report(
        string code = "core_drafts",
        string module = ModuleCodes.Core,
        string function = "reports.core_drafts",
        IReadOnlyList<string>? roles = null,
        int rowLimit = 1000,
        IReadOnlyList<ReportParameter>? parameters = null) =>
        new()
        {
            Code = code,
            ModuleCode = module,
            NameKey = "core.report.drafts",
            FunctionName = function,
            AllowedRoles = roles ?? [],
            RowLimit = rowLimit,
            Parameters = parameters ?? [],
        };
}
