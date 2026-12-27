using IBK.Bots.Core.Abstractions.Reports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace IBK.Bots.Reporting;

/// <summary>
/// The two renderers, registered by the Host (plan/19 §4). This is the whole of the seam: Core declares
/// <see cref="IReportRenderer"/> and asks for whichever ones exist, this project implements two, and the
/// composition root is the only place that knows both — which is why a change to how a PDF is drawn cannot reach
/// the engine, and why a process built without this project still runs, with the file buttons answering honestly
/// that the format is not available.
/// </summary>
public static class ReportingServiceCollectionExtensions
{
    public static IServiceCollection AddBotsReporting(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IReportRenderer, PdfTableRenderer>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IReportRenderer, XlsxTableRenderer>());

        // A module's own multi-sheet report (plan/22 §4): the same seam, one tab per table instead of one file per table.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkbookRenderer, XlsxWorkbookRenderer>());
        return services;
    }
}
