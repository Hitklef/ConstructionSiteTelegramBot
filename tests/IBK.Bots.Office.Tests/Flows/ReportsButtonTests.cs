using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Office.Tests.Flows;

/// <summary>
/// «📊 Звіти» on the estimator's menu (owner, 2026-10-15): with the Mini App published the button opens the app's
/// list of reports, signed for the person; without it the same button starts the chat flow that sends the file.
/// The office module knows neither — it reads the operation's page route and asks the platform for the link.
/// </summary>
public sealed class ReportsButtonTests
{
    [DatabaseFact]
    public async Task WithTheMiniAppPublishedTheReportsButtonOpensTheReportsPageAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(
            nameof(WithTheMiniAppPublishedTheReportsButtonOpensTheReportsPageAsync),
            configure: static services => services.Configure<MiniAppOptions>(static options => options.BaseUrl = "https://bot.test"));

        await bot.OpenAsync();

        string caption = bot.Text("materials.op.report");
        Assert.Contains(caption, bot.Buttons);
        string? url = bot.WebAppOf(caption);
        Assert.NotNull(url);
        Assert.StartsWith("https://bot.test/app/" + MiniAppRoutes.ReportsList + "?" + LaunchTicket.QueryName + "=", url, StringComparison.Ordinal);

        // The other buttons are what they were: the queue and the chat operations, none of them a page.
        Assert.Null(bot.WebAppOf(bot.Text("office.menu.queue")));
        Assert.Null(bot.WebAppOf(bot.Text("materials.op.import_sheet")));
    }

    [DatabaseFact]
    public async Task WithoutTheMiniAppTheReportsButtonIsTheChatFlowAsync()
    {
        await using OfficeHarness bot = await OfficeHarness.StartAsync(nameof(WithoutTheMiniAppTheReportsButtonIsTheChatFlowAsync));

        await bot.OpenAsync();
        string caption = bot.Text("materials.op.report");
        Assert.Contains(caption, bot.Buttons);
        Assert.Null(bot.WebAppOf(caption));

        // Pressed, it is the materials flow: one object, so the picker fills it in and the report is attempted at once.
        await bot.SendAsync(caption);
        Assert.Contains(bot.Text("materials.report.empty", bot.Site.Name), bot.Messages[^2], StringComparison.Ordinal);
    }
}
