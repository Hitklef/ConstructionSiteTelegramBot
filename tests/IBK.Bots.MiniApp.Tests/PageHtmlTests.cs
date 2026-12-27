using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Reports;

namespace IBK.Bots.MiniApp.Tests;

/// <summary>
/// The HTML, asserted as a string — which is what writing the pages by hand rather than in Razor bought (plan/20 §1).
/// The assertions that matter are the two a page can get wrong in a way nobody notices until it is too late: that
/// every value a person or a database put on the page is encoded, and that a numeric column carries its raw value so
/// sorting it sorts numbers.
/// </summary>
public sealed class PageHtmlTests
{
    [Fact]
    public void ThePageIsAWholeDocumentWithTelegramsScript()
    {
        string html = PageHtml.Render(new MiniAppPage("Заявки") { Lead = "Об'єктів: 2" }, "uk");

        Assert.StartsWith("<!DOCTYPE html>", html, StringComparison.Ordinal);
        Assert.Contains("<html lang=\"uk\">", html, StringComparison.Ordinal);
        Assert.Contains(PageHtml.TelegramScript, html, StringComparison.Ordinal);
        Assert.Contains("<title>Заявки</title>", html, StringComparison.Ordinal);
        Assert.Contains("Об&#x27;єктів: 2", html, StringComparison.Ordinal);
        Assert.EndsWith("</html>\n", html, StringComparison.Ordinal);
    }

    /// <summary>
    /// The one that would be a hole. A supplier called <c>&lt;script&gt;</c> is a name in a database, and it reaches
    /// this page the same way every other name does.
    /// </summary>
    [Fact]
    public void EverythingOnThePageIsEncoded()
    {
        ReportColumn column = new("name", "<b>Назва</b>", ReportColumnFormats.Text);
        MiniAppPage page = new("<script>alert(1)</script>")
        {
            Lead = "Мет&Буд \"ТОВ\"",
            Table = new MiniAppTable([column], [[new ReportCell("<img src=x onerror=alert(1)>", null)]]),
            Notes = ["a < b"],
        };

        string html = PageHtml.Render(page, "uk");

        Assert.DoesNotContain("<script>alert", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<img src=x", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>Назва</b>", html, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html, StringComparison.Ordinal);
        Assert.Contains("Мет&amp;Буд", html, StringComparison.Ordinal);
        Assert.Contains("a &lt; b", html, StringComparison.Ordinal);
    }

    /// <summary>
    /// Part 19's two-sided cell, spent: the text is what a person reads and <c>data-v</c> is what the sort compares,
    /// so a column of money sorts as money and not as the strings «1 200,00 ₴» happen to be.
    /// </summary>
    [Fact]
    public void ANumericColumnCarriesItsRawValueForSorting()
    {
        MiniAppPage page = new("Витрати")
        {
            Table = new MiniAppTable(
                [
                    new ReportColumn("name", "Назва", ReportColumnFormats.Text),
                    new ReportColumn("amount", "Сума", ReportColumnFormats.Money),
                ],
                [[new ReportCell("Цемент", "Цемент"), new ReportCell("1 200,00 ₴", 1200.00m)]]),
        };

        string html = PageHtml.Render(page, "uk");

        Assert.Contains("<td class=\"n\" data-v=\"1200.00\">1 200,00 ₴</td>", html, StringComparison.Ordinal);
        // And a text column carries no value to sort by, so it sorts by what it says.
        Assert.Contains("<td>Цемент</td>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void TotalsAndPagingAreDrawnUnderTheTable()
    {
        ReportColumn amount = new("amount", "Сума", ReportColumnFormats.Money);
        MiniAppPage page = new("Витрати")
        {
            Table = new MiniAppTable([amount], [[new ReportCell("100,00 ₴", 100m)]])
            {
                Totals = [new ReportTotal(amount, "4 944,24 ₴")],
                Page = 2,
                Pages = 5,
            },
        };

        string html = PageHtml.Render(page, "uk");

        Assert.Contains("<tfoot><tr><td class=\"n\">4 944,24 ₴</td></tr></tfoot>", html, StringComparison.Ordinal);
        Assert.Contains("2 / 5", html, StringComparison.Ordinal);
    }

    /// <summary>An empty result says so; it does not draw a table with a head and nothing under it.</summary>
    [Fact]
    public void AnEmptyTableIsASentence()
    {
        MiniAppPage page = new("Витрати")
        {
            Table = new MiniAppTable([new ReportColumn("a", "A", ReportColumnFormats.Text)], []),
            Empty = "За цими фільтрами записів нема.",
        };

        string html = PageHtml.Render(page, "uk");

        Assert.DoesNotContain("<table>", html, StringComparison.Ordinal);
        Assert.Contains("За цими фільтрами записів нема.", html, StringComparison.Ordinal);
    }

    /// <summary>A link is a page of this app; the one that closes it is a button, because it is not a destination.</summary>
    [Fact]
    public void LinksPointInsideTheAppAndTheCloseButtonIsAButton()
    {
        MiniAppPage page = new("Кабінет")
        {
            Links = [new MiniAppLink("requests?object=7", "Заявки"), MiniAppLink.Close("◀️ Назад у чат")],
        };

        string html = PageHtml.Render(page, "uk");

        Assert.Contains("<a href=\"/app/requests?object=7\">Заявки</a>", html, StringComparison.Ordinal);
        Assert.Contains("<button type=\"button\" class=\"close\">◀️ Назад у чат</button>", html, StringComparison.Ordinal);

        // Nothing on a page of this app points off it (plan/20 §4: a link is a route or nothing).
        Assert.DoesNotContain("href=\"http", html, StringComparison.Ordinal);
    }

    /// <summary>
    /// Cyrillic is written as itself — the page is UTF-8, and a default encoder would spend four bytes a letter on a
    /// Ukrainian page for no safety. An emoji is above the range an encoder can be told to allow, so it comes back as
    /// a numeric reference; that renders identically everywhere and is recorded here so nobody takes it for a bug.
    /// </summary>
    [Fact]
    public void CyrillicIsLiteralAndAnEmojiIsAReference()
    {
        string html = PageHtml.Render(new MiniAppPage("Заявки") { Notes = ["📋"] }, "uk");

        Assert.Contains("<title>Заявки</title>", html, StringComparison.Ordinal);
        Assert.Contains("&#x1F4CB;", html, StringComparison.Ordinal);
    }

    /// <summary>A row shorter than the header is a bug somewhere else; the page still renders rather than throwing.</summary>
    [Fact]
    public void AShortRowIsDrawnAsEmptyCells()
    {
        MiniAppPage page = new("Витрати")
        {
            Table = new MiniAppTable(
                [
                    new ReportColumn("a", "A", ReportColumnFormats.Text),
                    new ReportColumn("b", "B", ReportColumnFormats.Text),
                ],
                [[new ReportCell("один", "один")]]),
        };

        string html = PageHtml.Render(page, "uk");

        Assert.Contains("<td>один</td><td></td>", html, StringComparison.Ordinal);
    }

    /// <summary>
    /// A form (2026-10-06): every kind of field is a plain control under its key, the required ones are marked, the
    /// values and ticks already given are on the controls, the submit carries the caption, and the script sends the
    /// values back into the chat — and every caption and value is encoded like everything else on a page.
    /// </summary>
    [Fact]
    public void AFormRendersEveryKindOfFieldAndSendsBackIntoTheChat()
    {
        MiniAppPage page = new("Нова людина")
        {
            Form = new MiniAppForm(
                "person",
                [
                    new MiniAppField("name", "ПІБ", MiniAppFieldKind.Text) { Value = "Олег <Новак>", Required = true, Hint = "2–200" },
                    new MiniAppField("phone", "Телефон", MiniAppFieldKind.Phone) { Value = "+380501234567" },
                    new MiniAppField("roles", "Ролі", MiniAppFieldKind.Ticks) { Values = ["foreman"], Options = [new MiniAppOption("foreman", "👷 Прораб"), new MiniAppOption("office", "🧮 Кошторисник")], Required = true },
                    new MiniAppField("all", "🌐 Усі об'єкти", MiniAppFieldKind.Toggle) { Value = "1" },
                    new MiniAppField("lang", "Мова", MiniAppFieldKind.Choice) { Value = "en", Options = [new MiniAppOption("uk", "Українська"), new MiniAppOption("en", "English")] },
                ],
                "Готово → у чат")
            {
                Required = "Заповніть це поле",
            },
        };

        string html = PageHtml.Render(page, "uk");

        Assert.Contains("<form id=\"f\" data-id=\"person\" data-required=\"Заповніть це поле\"", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"field\" data-k=\"name\" data-kind=\"text\" data-req=\"1\">", html, StringComparison.Ordinal);
        Assert.Contains("value=\"Олег &lt;Новак&gt;\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<Новак>", html, StringComparison.Ordinal);
        Assert.Contains("type=\"tel\"", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"field\" data-k=\"phone\" data-kind=\"phone\">", html, StringComparison.Ordinal);
        Assert.Contains("name=\"roles\" value=\"foreman\" checked>", html, StringComparison.Ordinal);
        Assert.Contains("name=\"roles\" value=\"office\">", html, StringComparison.Ordinal);
        Assert.Contains("name=\"all\" value=\"1\" checked>", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"en\" selected>English</option>", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"uk\">Українська</option>", html, StringComparison.Ordinal);
        Assert.Contains("<p class=\"hint\">2–200</p>", html, StringComparison.Ordinal);
        Assert.Contains("<button type=\"submit\" class=\"submit\">Готово → у чат</button>", html, StringComparison.Ordinal);
        Assert.Contains("tg.sendData(data)", html, StringComparison.Ordinal);
        Assert.DoesNotContain("fetch(", html, StringComparison.Ordinal);

        // The owner's first edit from a row (2026-10-07): «Готово → у чат» did nothing. The send was guarded by init
        // data, which a page opened from the bottom keyboard never has; it asks only whether this is Telegram now,
        // and the button under the form is the one that sends — there is no second, hidden one.
        Assert.Contains("tg.platform !== 'unknown'", html, StringComparison.Ordinal);
        Assert.DoesNotContain("initData", html, StringComparison.Ordinal);
        Assert.DoesNotContain("MainButton", html, StringComparison.Ordinal);
        Assert.DoesNotContain("body.tg", html, StringComparison.Ordinal);
    }

    /// <summary>
    /// A list whose rows open their record (2026-10-06): a row with a route is a link to it under <c>/app/</c> and has
    /// a ✏️ of its own in a last column; a row without one is a plain row with an empty cell there; the totals row
    /// gets the empty cell too, so the columns stay in line.
    /// </summary>
    [Fact]
    public void ARowWithARouteOpensItsRecord()
    {
        MiniAppPage page = new("Люди")
        {
            Table = new MiniAppTable(
                [new ReportColumn("name", "ПІБ", ReportColumnFormats.Text), new ReportColumn("n", "N", ReportColumnFormats.Number)],
                [[new ReportCell("Олег", "Олег"), new ReportCell("1", 1)], [new ReportCell("Ганна", "Ганна"), new ReportCell("2", 2)]])
            {
                RowRoutes = ["admin/person?user=7", null],
                Totals = [new ReportTotal(new ReportColumn("n", "N", ReportColumnFormats.Number), "3")],
            },
        };

        string html = System.Net.WebUtility.HtmlDecode(PageHtml.Render(page, "uk"));

        Assert.Contains("<th class=\"e\"></th></tr></thead>", html, StringComparison.Ordinal);
        Assert.Contains("<tr class=\"go\" data-href=\"/app/admin/person?user=7\"><td>Олег</td>", html, StringComparison.Ordinal);
        Assert.Contains("<td class=\"e\"><a href=\"/app/admin/person?user=7\">✏️</a></td></tr>", html, StringComparison.Ordinal);
        Assert.Contains("<tr><td>Ганна</td><td class=\"n\" data-v=\"2\">2</td><td class=\"e\"></td></tr>", html, StringComparison.Ordinal);
        Assert.Contains("<td class=\"n\">3</td><td></td></tr></tfoot>", html, StringComparison.Ordinal);
        Assert.Contains("querySelectorAll('tr.go')", html, StringComparison.Ordinal);
    }

    /// <summary>A table without routes has no ✏️ column and no row is a link.</summary>
    [Fact]
    public void ATableWithoutRoutesHasNoLinks()
    {
        MiniAppPage page = new("Журнал")
        {
            Table = new MiniAppTable([new ReportColumn("m", "M", ReportColumnFormats.Text)], [[new ReportCell("x", "x")]]),
        };

        string html = PageHtml.Render(page, "uk");

        Assert.DoesNotContain("class=\"e\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<tr class=\"go\"", html, StringComparison.Ordinal);
    }

    /// <summary>
    /// A hidden field (2026-10-06) is the record the form is about: not shown, carried back as it was given — encoded
    /// like every other value, because the step reads it as a claim and the page must not make it anything more.
    /// </summary>
    [Fact]
    public void AHiddenFieldIsCarriedBackUnseen()
    {
        MiniAppPage page = new("Людина")
        {
            Form = new MiniAppForm(
                "person",
                [
                    new MiniAppField("name", "ПІБ", MiniAppFieldKind.Text) { Value = "Олег" },
                    new MiniAppField("user", string.Empty, MiniAppFieldKind.Hidden) { Value = "7\"><b>" },
                ],
                "Готово"),
        };

        string html = PageHtml.Render(page, "uk");

        Assert.Contains("<div class=\"field hidden\" data-k=\"user\" data-kind=\"hidden\">", html, StringComparison.Ordinal);
        Assert.Contains("<input type=\"hidden\" name=\"user\" value=\"7&quot;&gt;&lt;b&gt;\">", html, StringComparison.Ordinal);
        Assert.Contains(".field.hidden{display:none}", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<label for=\"user\">", html, StringComparison.Ordinal);
    }

    /// <summary>
    /// A heading and a number (2026-10-07, the delivery correction form): the heading is a heading — no field, no name,
    /// nothing the script reads or sends — and a number is a text input with the phone's decimal keyboard.
    /// </summary>
    [Fact]
    public void ASectionIsAHeadingAndANumberGetsTheDecimalKeyboard()
    {
        MiniAppPage page = new("Накладна")
        {
            Form = new MiniAppForm(
                "delivery",
                [
                    new MiniAppField("s1", "1. Цемент <М500>", MiniAppFieldKind.Section) { Hint = "РН-4512" },
                    new MiniAppField("q1", "Кількість", MiniAppFieldKind.Number) { Value = "20" },
                ],
                "Готово"),
        };

        string html = PageHtml.Render(page, "uk");

        Assert.Contains("<div class=\"section\"><h2>1. Цемент &lt;М500&gt;</h2><p class=\"hint\">РН-4512</p></div>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-k=\"s1\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"s1\"", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"field\" data-k=\"q1\" data-kind=\"number\">", html, StringComparison.Ordinal);
        Assert.Contains("<input id=\"q1\" name=\"q1\" type=\"text\" inputmode=\"decimal\" autocomplete=\"off\" value=\"20\">", html, StringComparison.Ordinal);
    }

    /// <summary>A page without a form has no form and no main button: the script's form part is inert.</summary>
    [Fact]
    public void APageWithoutAFormHasNoForm()
    {
        string html = PageHtml.Render(new MiniAppPage("Заявки"), "uk");

        Assert.DoesNotContain("<form", html, StringComparison.Ordinal);
        Assert.DoesNotContain("button.submit\">", html, StringComparison.Ordinal);
    }
}
