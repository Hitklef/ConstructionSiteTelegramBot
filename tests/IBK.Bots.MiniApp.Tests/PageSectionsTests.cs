using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Reports;

namespace IBK.Bots.MiniApp.Tests;

/// <summary>
/// A page of sections and a download link (2026-10-15, the report on the phone): each section is its heading, its
/// label–value lines and its table; a download link is Telegram's own download of a signed address, drawn only when
/// the shell could sign one.
/// </summary>
public sealed class PageSectionsTests
{
    [Fact]
    public void SectionsAreDrawnInOrderWithTheirLinesAndTables()
    {
        ReportColumn name = new("name", "Назва", ReportColumnFormats.Text);
        ReportColumn sum = new("sum", "Сума", ReportColumnFormats.Money);
        MiniAppPage page = new("Звіт")
        {
            Lead = "Обʼєкт: Соняшник",
            Sections =
            [
                new MiniAppSection("Підсумок") { Lines = [new MiniAppLine("Закуплено, грн", "7 500,00"), new MiniAppLine("Позицій <очікує>", "1")] },
                new MiniAppSection("1. За ПВР") { Table = new MiniAppTable([name, sum], [[new ReportCell("Цемент", "Цемент"), new ReportCell("7 500,00", 7500m)]]) },
                new MiniAppSection("Акти") { Table = new MiniAppTable([name, sum], []), Empty = "Актів нема." },
            ],
        };

        string html = PageHtml.Render(page, "uk");

        int summary = html.IndexOf("<section>\n<h2>Підсумок</h2>", StringComparison.Ordinal);
        int block = html.IndexOf("<section>\n<h2>1. За ПВР</h2>", StringComparison.Ordinal);
        int acts = html.IndexOf("<section>\n<h2>Акти</h2>", StringComparison.Ordinal);
        Assert.True(summary >= 0 && block > summary && acts > block);
        Assert.Contains("<dt>Закуплено, грн</dt><dd>7 500,00</dd>", html, StringComparison.Ordinal);
        Assert.Contains("<dt>Позицій &lt;очікує&gt;</dt><dd>1</dd>", html, StringComparison.Ordinal);
        Assert.Contains("<td class=\"n\" data-v=\"7500\">7 500,00</td>", html, StringComparison.Ordinal);
        Assert.Contains("<p class=\"empty\">Актів нема.</p>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void ADownloadLinkCarriesTheSignedAddressAndTheFileName()
    {
        MiniAppPage page = new("Звіт")
        {
            Links =
            [
                MiniAppLink.Download("materials/report/xlsx?object=7", "⬇️ Завантажити .xlsx", "Матеріали_SON_2026-10-15.xlsx"),
                new MiniAppLink("reports/list", "◀️ До списку"),
                MiniAppLink.Close("◀️ Назад у чат"),
            ],
        };

        string html = PageHtml.Render(page, "uk", static route => "https://bot.test/app/files/" + route + "&ticket=main.1.2.sig");

        Assert.Contains(
            "<a class=\"dl\" href=\"https://bot.test/app/files/materials/report/xlsx?object=7&amp;ticket=main.1.2.sig\" download=\"Матеріали_SON_2026-10-15.xlsx\" data-name=\"Матеріали_SON_2026-10-15.xlsx\">⬇️ Завантажити .xlsx</a>",
            html,
            StringComparison.Ordinal);
        Assert.Contains("<a href=\"/app/reports/list\">◀️ До списку</a>", html, StringComparison.Ordinal);
        Assert.Contains("tg.downloadFile({ url: link.href, file_name: link.dataset.name })", html, StringComparison.Ordinal);
    }

    /// <summary>Without a signed address — the app unpublished, the bot without a token — the link is not drawn at all.</summary>
    [Fact]
    public void ADownloadLinkWithoutASignedAddressIsNotDrawn()
    {
        MiniAppPage page = new("Звіт")
        {
            Links = [MiniAppLink.Download("materials/report/xlsx?object=7", "⬇️ Завантажити .xlsx", "a.xlsx"), MiniAppLink.Close("◀️")],
        };

        string html = PageHtml.Render(page, "uk");

        Assert.DoesNotContain("class=\"dl\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Завантажити", html, StringComparison.Ordinal);
    }
}
