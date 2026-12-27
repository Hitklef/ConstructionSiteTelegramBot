using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Reports;

namespace IBK.Bots.MiniApp.Tests;

/// <summary>
/// The search over every table and the picker (plan/20 revision 2026-10-22). What the markup must carry for the
/// script to do its work: the switch's options are the text columns only, the count line knows its words, every
/// picker row carries its key, number, name, unit and step, the chips name the frequent positions, and everything a
/// person or a sheet wrote is encoded.
/// </summary>
public sealed class SearchAndPickerTests
{
    [Fact]
    public void EveryTableGetsASearchWithItsTextColumnsOnly()
    {
        MiniAppTable table = new(
            [
                new ReportColumn("name", "Найменування", ReportColumnFormats.Text),
                new ReportColumn("qty", "К-сть", ReportColumnFormats.Number),
                new ReportColumn("at", "Коли", ReportColumnFormats.DateTime),
                new ReportColumn("status", "Стан", ReportColumnFormats.Text),
            ],
            [[new ReportCell("Цемент", "Цемент"), new ReportCell("40", 40m), new ReportCell("12.10", null), new ReportCell("нова", "нова")]])
        {
            Page = 2,
            Pages = 3,
        };
        MiniAppPage page = new("Заявки")
        {
            Table = table,
            Sections = [new MiniAppSection("Акти") { Table = table }],
        };

        string html = PageHtml.Render(page, "uk", static _ => null, new MiniAppSearchTexts("Пошук тут", "Будь-де", "Є {0} з {1}", "Лише ця сторінка"));

        // Two tables, two searches; the switch offers the two text columns under «everything».
        Assert.Equal(2, Count(html, "<input type=\"search\" class=\"q\" placeholder=\"Пошук тут\""));
        Assert.Equal(2, Count(html, "<option value=\"-1\">Будь-де</option><option value=\"0\">Найменування</option><option value=\"3\">Стан</option></select>"));
        Assert.DoesNotContain("<option value=\"1\">", html, StringComparison.Ordinal);
        Assert.Contains("<p class=\"found\" data-t=\"Є {0} з {1}\"></p>", html, StringComparison.Ordinal);
        Assert.Contains("2 / 3 · Лише ця сторінка", html, StringComparison.Ordinal);

        // An empty table has nothing to search, and the shell's own words serve a page rendered without the host.
        string empty = PageHtml.Render(new MiniAppPage("Порожньо") { Table = new MiniAppTable(table.Columns, []), Empty = "Нічого" }, "uk");
        Assert.DoesNotContain("class=\"q\"", empty, StringComparison.Ordinal);
        Assert.Contains(MiniAppSearchTexts.Default.AllFields, PageHtml.Render(page, "uk"), StringComparison.Ordinal);
    }

    [Fact]
    public void ThePickerCarriesEveryRowAndTheChipsAndEncodesWhatTheSheetWrote()
    {
        MiniAppPickerTexts words = new(
            "Пошук", "Усі", "№", "Назва", "Знайдено {0} з {1}", "Часто:", "Замовлено: {0} {1}", "закінчився", "З відомості", "Поза",
            "Немає? Додати", "приклад", "підказка", "Додати", "Нічого", "Нічого не вибрано", "Вибрано {0}", "Далі", "Не більше {0}", "Не число", "Задовго",
            "Назва матеріалу", "Кількість", "Одиниця", "Без назви", "Ціле для «{0}»");
        MiniAppPicker picker = new(
            "mt_pick",
            [
                new MiniAppPickerItem("101", "1", "Цемент <М500>", "мішок", 1m) { Ordered = 40m, Quantity = 12m },
                new MiniAppPickerItem("102", "2", "Арматура \"12\"", "т", 0.1m) { Ordered = 1.5m, Exhausted = true },
                new MiniAppPickerItem("103", "3", "Пісок", "м³", 0.1m),
            ],
            words)
        {
            Frequent = ["102", "999", "101"],
            MaximumLines = 50,
            OffLines = [new MiniAppPickerLine("Скотч армований", 10m, "шт"), new MiniAppPickerLine("Фарба", 1.5m, "л")],
            Units = ["шт", "кг", "м²"],
        };

        string html = PageHtml.Render(new MiniAppPage("Нова заявка") { Picker = picker }, "uk");

        Assert.Contains("<div id=\"pk\" data-id=\"mt_pick\" data-max=\"50\"", html, StringComparison.Ordinal);
        Assert.Contains("data-chosen=\"Вибрано {0}\"", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"row\" data-k=\"101\" data-no=\"1\" data-name=\"Цемент &lt;М500&gt;\" data-unit=\"мішок\" data-step=\"1\" data-q=\"12\">", html, StringComparison.Ordinal);
        Assert.Contains("data-k=\"102\" data-no=\"2\" data-name=\"Арматура &quot;12&quot;\" data-unit=\"т\" data-step=\"0.1\">", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Цемент <М500>", html, StringComparison.Ordinal);

        // What was ordered, with the comma people write; the mark on the one that ran out; nothing under the third.
        Assert.Contains("<div class=\"sub\">Замовлено: 40 мішок</div>", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"sub\">Замовлено: 1,5 т · <span class=\"out\">закінчився</span></div>", html, StringComparison.Ordinal);
        Assert.Equal(2, Count(html, "<div class=\"sub\">"));

        // The chips, in the order given, only for positions the list has.
        Assert.Contains("<button type=\"button\" class=\"chip\" data-go=\"102\">Арматура &quot;12&quot;</button><button type=\"button\" class=\"chip\" data-go=\"101\">Цемент &lt;М500&gt;</button></div>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("data-go=\"999\"", html, StringComparison.Ordinal);

        // The form for what the sheet does not have (2026-10-26): a name, a quantity, the units to choose from — and
        // the words the script says when a field is wrong; then the bar, and the search switch with the picker's three options.
        Assert.Contains("<a id=\"paddlink\" role=\"button\" tabindex=\"0\">Немає? Додати</a>", html, StringComparison.Ordinal);
        Assert.Contains("<label for=\"pname\">Назва матеріалу</label><input type=\"text\" id=\"pname\" maxlength=\"300\" autocomplete=\"off\" placeholder=\"приклад\">", html, StringComparison.Ordinal);
        Assert.Contains("<label for=\"pqty\">Кількість</label><input type=\"text\" id=\"pqty\" inputmode=\"decimal\"", html, StringComparison.Ordinal);
        Assert.Contains("<label for=\"punit\">Одиниця</label><select id=\"punit\"><option value=\"шт\">шт</option><option value=\"кг\">кг</option><option value=\"м²\">м²</option></select>", html, StringComparison.Ordinal);
        Assert.Contains("<button type=\"button\" id=\"paddbtn\">Додати</button>", html, StringComparison.Ordinal);
        Assert.Contains("data-badname=\"Без назви\" data-whole=\"Ціле для «{0}»\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<textarea", html, StringComparison.Ordinal);
        Assert.Contains("<button type=\"button\" id=\"pnext\" disabled>Далі</button>", html, StringComparison.Ordinal);
        Assert.Contains("<option value=\"all\">Усі</option><option value=\"no\">№</option><option value=\"name\">Назва</option>", html, StringComparison.Ordinal);

        // The written lines the person is coming back to: rows of their own, «Д-n», a tenth for a measured unit, with
        // their quantity — and the name in a field, so a slip is fixed in place; a sheet row's name is text.
        Assert.Contains("<div class=\"group offg\">Поза</div>", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"row off\" data-k=\"off1\" data-no=\"Д-1\" data-name=\"Скотч армований\" data-unit=\"шт\" data-step=\"1\" data-q=\"10\">", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"no\">Д-1</div><div class=\"name\"><input class=\"oname\" type=\"text\" maxlength=\"300\" autocomplete=\"off\" value=\"Скотч армований\" aria-label=\"Назва матеріалу\"></div>", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"no\">3</div><div class=\"name\">Пісок</div>", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"row off\" data-k=\"off2\" data-no=\"Д-2\" data-name=\"Фарба\" data-unit=\"л\" data-step=\"0.1\" data-q=\"1.5\">", html, StringComparison.Ordinal);
        Assert.Contains("data-toolong=\"Задовго\"", html, StringComparison.Ordinal);

        // A sheet with nothing on it: no group heading, still the box.
        string bare = PageHtml.Render(new MiniAppPage("Нова заявка") { Picker = new MiniAppPicker("mt_pick", [], words) }, "uk");
        Assert.DoesNotContain("<div class=\"group\">", bare, StringComparison.Ordinal);
        Assert.Contains("id=\"paddlink\"", bare, StringComparison.Ordinal);
        Assert.Contains("<select id=\"punit\"></select>", bare, StringComparison.Ordinal);

        // No off-sheet positions allowed: no form at all.
        string closed = PageHtml.Render(new MiniAppPage("Нова заявка") { Picker = new MiniAppPicker("mt_pick", [], words) { AllowsOffSheet = false } }, "uk");
        Assert.DoesNotContain("id=\"paddlink\"", closed, StringComparison.Ordinal);
    }

    /// <summary>
    /// The picker in its delivery dress (plan/16 §11): what arrived so far under a row and a tap for the rest, the
    /// money and the «замість» choice on the form and on every row off the list, and the extra words on the root.
    /// </summary>
    [Fact]
    public void TheDeliveryDressCarriesWhatArrivedTheMoneyAndTheReplacementChoice()
    {
        MiniAppPickerTexts words = new(
            "Пошук", "Усі", "№", "Назва", "Знайдено {0} з {1}", "Часто:", "Замовлено: {0} {1}", "закінчився", "З заявки", "Поза",
            "Немає? Додати", "приклад", "підказка", "Додати", "Нічого", "Нічого не вибрано", "Прийшло {0}", "Надіслати", "Не більше {0}", "Не число", "Задовго",
            "Назва матеріалу", "Кількість", "Одиниця", "Без назви", "Ціле для «{0}»")
        {
            Received = "Прийшло {0} із {1}",
            Left = "лишилось {0} →",
            Complete = "повністю",
            Money = "Вартість, ₴",
            BadMoney = "Не гроші",
            Instead = "Замість",
            InsteadNone = "— ні —",
        };
        MiniAppPicker picker = new(
            "mt_delivery_pick",
            [
                new MiniAppPickerItem("501", "12", "Цемент М400", "мішок", 1m) { Ordered = 50m, Delivered = 20m },
                new MiniAppPickerItem("502", "21", "Арматура", "м", 0.1m) { Ordered = 400m, Delivered = 400m },
            ],
            words)
        {
            Units = ["шт", "рул"],
            TakesMoney = true,
            TakesInstead = true,
            OffLines = [new MiniAppPickerLine("Плівка", 2m, "рул") { SumKop = 1240_50, InsteadKey = "501" }],
        };

        string html = PageHtml.Render(new MiniAppPage("Що прийшло") { Picker = picker }, "uk");

        Assert.Contains("data-received=\"Прийшло {0} із {1}\" data-left=\"лишилось {0} →\" data-complete=\"повністю\" data-moneylabel=\"Вартість, ₴\" data-badmoney=\"Не гроші\" data-insteadlabel=\"Замість\" data-insteadnone=\"— ні —\" data-money=\"1\" data-instead=\"1\">", html, StringComparison.Ordinal);
        Assert.Contains("data-k=\"501\" data-no=\"12\" data-name=\"Цемент М400\" data-unit=\"мішок\" data-step=\"1\" data-left=\"30\">", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"sub\">Прийшло 20 із 50 · <a class=\"left\" role=\"button\" tabindex=\"0\">лишилось 30 →</a></div>", html, StringComparison.Ordinal);
        Assert.Contains("data-k=\"502\" data-no=\"21\" data-name=\"Арматура\" data-unit=\"м\" data-step=\"0.1\" data-left=\"0\">", html, StringComparison.Ordinal);
        Assert.Contains("<div class=\"sub\">Прийшло 400 із 400 · <span class=\"out\">повністю</span></div>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<div class=\"sub\">Замовлено:", html, StringComparison.Ordinal);

        // The form's two extra fields, with the list's items as the «замість» options.
        Assert.Contains("<label for=\"pmoney\">Вартість, ₴</label><input type=\"text\" id=\"pmoney\" inputmode=\"decimal\"", html, StringComparison.Ordinal);
        Assert.Contains("<label for=\"pinstead\">Замість</label><select id=\"pinstead\"><option value=\"\">— ні —</option><option value=\"501\">12. Цемент М400</option><option value=\"502\">21. Арматура</option></select>", html, StringComparison.Ordinal);

        // A row off the list the person is coming back to: its money and its choice, as given.
        Assert.Contains("<div class=\"extra\"><label>Вартість, ₴</label><input class=\"money\" type=\"text\" inputmode=\"decimal\" autocomplete=\"off\" placeholder=\"0\" value=\"1240,5\"></div>", html, StringComparison.Ordinal);
        Assert.Contains("<select class=\"inst\"><option value=\"\">— ні —</option><option value=\"501\" selected>12. Цемент М400</option>", html, StringComparison.Ordinal);

        // Without the two, the request dress has neither field nor root flag.
        string plain = PageHtml.Render(new MiniAppPage("Нова заявка") { Picker = picker with { TakesMoney = false, TakesInstead = false, OffLines = [] } }, "uk");
        Assert.DoesNotContain("id=\"pmoney\"", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"pinstead\"", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("data-money=", plain, StringComparison.Ordinal);
    }

    private static int Count(string html, string fragment)
    {
        int count = 0;
        for (int at = html.IndexOf(fragment, StringComparison.Ordinal); at >= 0; at = html.IndexOf(fragment, at + fragment.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
