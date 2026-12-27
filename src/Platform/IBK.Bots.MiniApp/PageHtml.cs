using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Reports;

namespace IBK.Bots.MiniApp;

/// <summary>
/// A <see cref="MiniAppPage"/> as the bytes a phone renders (plan/20 §1: no Razor). Everything a person or a database
/// put into the page goes through <see cref="HtmlEncoder"/> — the same encoder Razor uses — and nothing else is ever
/// concatenated into markup, so the encoding is a property of this one file rather than a habit spread over many.
/// <para>
/// The page carries no framework and no build step: one stylesheet, one script, both inline, plus Telegram's own
/// <c>telegram-web-app.js</c>, which is the only thing loaded from anywhere else and the only host the content
/// security policy allows.
/// </para>
/// </summary>
internal static class PageHtml
{
    /// <summary>Telegram's script, the one external resource; the CSP names this host and no other.</summary>
    public const string TelegramScript = "https://telegram.org/js/telegram-web-app.js";

    public static string Render(MiniAppPage page, string language) => Render(page, language, static _ => null);

    /// <summary>
    /// The page, with <paramref name="fileUrl"/> answering each download link's route with the absolute, signed address
    /// Telegram's client is to fetch — or null, when the app is not published or the bot cannot sign, in which case the
    /// link is not drawn: a button that leads to a 401 is worse than no button. <paramref name="search"/> is the words
    /// of the search drawn over every table (2026-10-22), in the reader's language; null is the shell's own Ukrainian.
    /// </summary>
    public static string Render(MiniAppPage page, string language, Func<string, string?> fileUrl, MiniAppSearchTexts? search = null)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(fileUrl);
        search ??= MiniAppSearchTexts.Default;

        StringBuilder html = new(4096);
        html.Append("<!DOCTYPE html>\n<html lang=\"").Append(Text(language)).Append("\">\n<head>\n");
        html.Append("<meta charset=\"utf-8\">\n");
        html.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1, viewport-fit=cover\">\n");
        html.Append("<meta name=\"referrer\" content=\"no-referrer\">\n");
        html.Append("<title>").Append(Text(page.Title)).Append("</title>\n");
        html.Append("<script src=\"").Append(TelegramScript).Append("\"></script>\n");
        html.Append("<style>").Append(Style).Append("</style>\n");
        html.Append("</head>\n<body>\n<main>\n");

        html.Append("<h1>").Append(Text(page.Title)).Append("</h1>\n");
        if (page.Lead is { Length: > 0 } lead)
        {
            html.Append("<p class=\"lead\">").Append(Text(lead)).Append("</p>\n");
        }

        if (page.Table is { } table)
        {
            if (table.IsEmpty)
            {
                html.Append("<p class=\"empty\">").Append(Text(page.Empty ?? string.Empty)).Append("</p>\n");
            }
            else
            {
                Table(html, table, search);
            }
        }
        else if (page.Empty is { Length: > 0 } empty && page.Sections.Count == 0 && page.Picker is null && !page.Links.Any(static link => !link.ClosesApp))
        {
            html.Append("<p class=\"empty\">").Append(Text(empty)).Append("</p>\n");
        }

        foreach (MiniAppSection section in page.Sections)
        {
            html.Append("<section>\n<h2>").Append(Text(section.Title)).Append("</h2>\n");
            if (section.Lines.Count > 0)
            {
                html.Append("<dl>\n");
                foreach (MiniAppLine line in section.Lines)
                {
                    html.Append("<dt>").Append(Text(line.Label)).Append("</dt><dd>").Append(Text(line.Value)).Append("</dd>\n");
                }

                html.Append("</dl>\n");
            }

            if (section.Table is { } part)
            {
                if (part.IsEmpty)
                {
                    html.Append("<p class=\"empty\">").Append(Text(section.Empty ?? page.Empty ?? string.Empty)).Append("</p>\n");
                }
                else
                {
                    Table(html, part, search);
                }
            }

            html.Append("</section>\n");
        }

        if (page.Form is { } form)
        {
            Form(html, form);
        }

        if (page.Picker is { } picker)
        {
            Picker(html, picker);
        }

        foreach (string note in page.Notes)
        {
            html.Append("<p class=\"note\">").Append(Text(note)).Append("</p>\n");
        }

        if (page.Links.Count > 0)
        {
            html.Append("<nav>\n");
            foreach (MiniAppLink link in page.Links)
            {
                if (link.ClosesApp)
                {
                    html.Append("<button type=\"button\" class=\"close\">").Append(Text(link.Caption)).Append("</button>\n");
                }
                else if (link.IsDownload)
                {
                    // Telegram's own download (Bot API 8.0) where the page runs inside it; a plain download elsewhere.
                    if (fileUrl(link.Route) is { } url)
                    {
                        html.Append("<a class=\"dl\" href=\"").Append(Text(url)).Append("\" download=\"").Append(Text(link.FileName!)).Append("\" data-name=\"").Append(Text(link.FileName!)).Append("\">").Append(Text(link.Caption)).Append("</a>\n");
                    }
                }
                else
                {
                    html.Append("<a href=\"/app/").Append(Text(link.Route)).Append("\">").Append(Text(link.Caption)).Append("</a>\n");
                }
            }

            html.Append("</nav>\n");
        }

        html.Append("</main>\n<script>").Append(Script).Append("</script>\n</body>\n</html>\n");
        return html.ToString();
    }

    /// <summary>
    /// The search over one table (2026-10-22): a box and a switch — every column, or one of the text columns — and
    /// the count under them. It is all on the phone, over the rows the page already carries; the script filters
    /// and never asks the server, so on a paged table it looks at this page only and says so.
    /// </summary>
    private static void Search(StringBuilder html, MiniAppTable table, MiniAppSearchTexts search)
    {
        html.Append("<div class=\"search\"><input type=\"search\" class=\"q\" placeholder=\"").Append(Text(search.Placeholder)).Append("\" autocomplete=\"off\" aria-label=\"").Append(Text(search.Placeholder)).Append("\">");
        html.Append("<select class=\"qf\" aria-label=\"").Append(Text(search.AllFields)).Append("\"><option value=\"-1\">").Append(Text(search.AllFields)).Append("</option>");
        for (int column = 0; column < table.Columns.Count; column++)
        {
            if (ReportColumnFormats.IsNumeric(table.Columns[column].Format) || table.Columns[column].Format is ReportColumnFormats.Date or ReportColumnFormats.DateTime)
            {
                // Numbers and dates are sorted, not searched for; «усі поля» still looks at them.
                continue;
            }

            html.Append("<option value=\"").Append(column.ToString(CultureInfo.InvariantCulture)).Append("\">").Append(Text(table.Columns[column].Label)).Append("</option>");
        }

        html.Append("</select></div>\n<p class=\"found\" data-t=\"").Append(Text(search.Found)).Append("\"></p>\n");
    }

    /// <summary>
    /// The table. Numeric cells carry their raw value in <c>data-v</c> so sorting a column of money sorts numbers
    /// rather than the strings they are written as — which is the one thing part 19's two-sided cell was for.
    /// </summary>
    private static void Table(StringBuilder html, MiniAppTable table, MiniAppSearchTexts search)
    {
        bool linked = table.RowRoutes.Count > 0;
        html.Append("<div class=\"tbl\">\n");
        Search(html, table, search);
        html.Append("<div class=\"scroll\"><table>\n<thead><tr>");
        for (int column = 0; column < table.Columns.Count; column++)
        {
            ReportColumn header = table.Columns[column];
            html.Append("<th data-c=\"").Append(column.ToString(CultureInfo.InvariantCulture)).Append('"');
            if (ReportColumnFormats.IsNumeric(header.Format))
            {
                html.Append(" class=\"n\"");
            }

            html.Append('>').Append(Text(header.Label)).Append("</th>");
        }

        if (linked)
        {
            html.Append("<th class=\"e\"></th>");
        }

        html.Append("</tr></thead>\n<tbody>\n");
        for (int index = 0; index < table.Rows.Count; index++)
        {
            IReadOnlyList<ReportCell> row = table.Rows[index];
            string? route = linked && index < table.RowRoutes.Count ? table.RowRoutes[index] : null;
            // A row that leads somewhere carries its address; the script makes the whole row a link, the ✏️ is one by itself.
            html.Append(route is null ? "<tr>" : "<tr class=\"go\" data-href=\"/app/" + Text(route) + "\">");
            for (int column = 0; column < table.Columns.Count; column++)
            {
                ReportCell cell = column < row.Count ? row[column] : ReportCell.Empty;
                bool numeric = ReportColumnFormats.IsNumeric(table.Columns[column].Format);
                html.Append(numeric ? "<td class=\"n\"" : "<td");
                if (numeric && cell.Value is not null)
                {
                    html.Append(" data-v=\"").Append(Text(Sortable(cell.Value))).Append('"');
                }

                html.Append('>').Append(Text(cell.Text)).Append("</td>");
            }

            if (linked)
            {
                html.Append(route is null ? "<td class=\"e\"></td>" : "<td class=\"e\"><a href=\"/app/" + Text(route) + "\">✏️</a></td>");
            }

            html.Append("</tr>\n");
        }

        html.Append("</tbody>\n");

        if (table.Totals.Count > 0)
        {
            html.Append("<tfoot><tr>");
            for (int column = 0; column < table.Columns.Count; column++)
            {
                ReportTotal? total = table.Totals.FirstOrDefault(item => item.Column.Name == table.Columns[column].Name);
                html.Append(total is null ? "<td>" : "<td class=\"n\">").Append(Text(total?.Total ?? string.Empty)).Append("</td>");
            }

            if (linked)
            {
                html.Append("<td></td>");
            }

            html.Append("</tr></tfoot>\n");
        }

        html.Append("</table></div>\n");

        if (table.Pages > 1)
        {
            html.Append("<p class=\"pages\">");
            html.Append(Text(table.Page.ToString(CultureInfo.InvariantCulture)))
                .Append(" / ")
                .Append(Text(table.Pages.ToString(CultureInfo.InvariantCulture)));
            html.Append(" · ").Append(Text(search.ThisPage));
            html.Append("</p>\n");
        }

        html.Append("</div>\n");
    }

    /// <summary>
    /// The picker (2026-10-22): every position as a row with a counter, the chips, the box for what the sheet does
    /// not have, and the bar that sends. The rows carry their key, number, name, unit and step as data attributes,
    /// and the script owns everything that moves; the texts travel on the root element the same way, because the
    /// shell has no language of its own.
    /// </summary>
    private static void Picker(StringBuilder html, MiniAppPicker picker)
    {
        MiniAppPickerTexts t = picker.Texts;
        html.Append("<div id=\"pk\" data-id=\"").Append(Text(picker.Id)).Append("\" data-max=\"").Append(picker.MaximumLines.ToString(CultureInfo.InvariantCulture)).Append('"');
        foreach ((string name, string value) in new[]
        {
            ("found", t.Found), ("ordered", t.Ordered), ("exhausted", t.Exhausted), ("nothing", t.Nothing),
            ("none", t.NothingChosen), ("chosen", t.Chosen), ("toomany", t.TooMany), ("badqty", t.BadQuantity), ("off", t.OffSheetGroup),
            ("toolong", t.TooLong), ("badname", t.BadName), ("whole", t.WholeOnly),
            ("received", t.Received), ("left", t.Left), ("complete", t.Complete), ("moneylabel", t.Money), ("badmoney", t.BadMoney),
            ("insteadlabel", t.Instead), ("insteadnone", t.InsteadNone),
        })
        {
            html.Append(" data-").Append(name).Append("=\"").Append(Text(value)).Append('"');
        }

        // What the rows off the list carry besides the counter (plan/16 §11): the line's money, the «замість» choice.
        if (picker.TakesMoney)
        {
            html.Append(" data-money=\"1\"");
        }

        if (picker.TakesInstead)
        {
            html.Append(" data-instead=\"1\"");
        }

        html.Append(">\n");
        html.Append("<div class=\"search\"><input type=\"search\" id=\"pq\" placeholder=\"").Append(Text(t.SearchPlaceholder)).Append("\" autocomplete=\"off\" aria-label=\"").Append(Text(t.SearchPlaceholder)).Append("\">");
        html.Append("<select id=\"pf\" aria-label=\"").Append(Text(t.AllFields)).Append("\"><option value=\"all\">").Append(Text(t.AllFields)).Append("</option><option value=\"no\">").Append(Text(t.NumberField)).Append("</option><option value=\"name\">").Append(Text(t.NameField)).Append("</option></select></div>\n");
        html.Append("<p class=\"found\" id=\"pfound\"></p>\n");

        Dictionary<string, MiniAppPickerItem> byKey = picker.Items.ToDictionary(static item => item.Key, StringComparer.Ordinal);
        List<MiniAppPickerItem> chips = [.. picker.Frequent.Where(byKey.ContainsKey).Select(key => byKey[key])];
        if (chips.Count > 0)
        {
            html.Append("<div class=\"chips\"><span>").Append(Text(t.Frequent)).Append("</span>");
            foreach (MiniAppPickerItem chip in chips)
            {
                html.Append("<button type=\"button\" class=\"chip\" data-go=\"").Append(Text(chip.Key)).Append("\">").Append(Text(chip.Name)).Append("</button>");
            }

            html.Append("</div>\n");
        }

        html.Append("<div class=\"rows\" id=\"prows\">\n");
        if (picker.Items.Count > 0)
        {
            html.Append("<div class=\"group\">").Append(Text(t.SheetGroup)).Append("</div>\n");
        }

        foreach (MiniAppPickerItem item in picker.Items)
        {
            Row(html, picker, item, line: null);
        }

        html.Append("<p class=\"empty\" id=\"pnothing\" hidden>").Append(Text(t.Nothing)).Append("</p>\n");
        if (picker.OffLines.Count > 0)
        {
            // What the person had written before coming back: rows like the ones the box adds, numbered «Д-n».
            html.Append("<div class=\"group offg\">").Append(Text(t.OffSheetGroup)).Append("</div>\n");
            for (int index = 0; index < picker.OffLines.Count; index++)
            {
                MiniAppPickerLine line = picker.OffLines[index];
                string number = (index + 1).ToString(CultureInfo.InvariantCulture);
                Row(
                    html,
                    picker,
                    new MiniAppPickerItem("off" + number, "Д-" + number, line.Name, line.Unit, MeasuredUnit(line.Unit) ? 0.1m : 1m) { Quantity = line.Quantity },
                    line);
            }
        }

        html.Append("</div>\n");

        if (picker.AllowsOffSheet)
        {
            // The form for what the sheet does not have (owner, 2026-10-26): a name, a quantity and a unit from a
            // list, each checked on the page, so nobody has to know a format — the row it adds is like any other.
            html.Append("<div class=\"add\"><a id=\"paddlink\" role=\"button\" tabindex=\"0\">").Append(Text(t.OffSheetLink)).Append("</a>\n");
            html.Append("<div id=\"paddbox\" class=\"addform\" hidden>\n");
            html.Append("<div class=\"field\"><label for=\"pname\">").Append(Text(t.OffName)).Append("</label><input type=\"text\" id=\"pname\" maxlength=\"300\" autocomplete=\"off\" placeholder=\"").Append(Text(t.OffSheetPlaceholder)).Append("\"><p class=\"error\"></p></div>\n");
            html.Append("<div class=\"two\"><div class=\"field\"><label for=\"pqty\">").Append(Text(t.OffQuantity)).Append("</label><input type=\"text\" id=\"pqty\" inputmode=\"decimal\" autocomplete=\"off\" placeholder=\"0\"><p class=\"error\"></p></div>\n");
            html.Append("<div class=\"field\"><label for=\"punit\">").Append(Text(t.OffUnit)).Append("</label><select id=\"punit\">");
            foreach (string unit in picker.Units)
            {
                html.Append("<option value=\"").Append(Text(unit)).Append("\">").Append(Text(unit)).Append("</option>");
            }

            html.Append("</select></div></div>\n");
            if (picker.TakesMoney)
            {
                html.Append("<div class=\"field\"><label for=\"pmoney\">").Append(Text(t.Money)).Append("</label><input type=\"text\" id=\"pmoney\" inputmode=\"decimal\" autocomplete=\"off\" placeholder=\"0\"><p class=\"error\"></p></div>\n");
            }

            if (picker.TakesInstead)
            {
                html.Append("<div class=\"field\"><label for=\"pinstead\">").Append(Text(t.Instead)).Append("</label><select id=\"pinstead\">");
                InsteadOptions(html, picker, null);
                html.Append("</select></div>\n");
            }

            html.Append("<p class=\"hint\">").Append(Text(t.OffSheetHint)).Append("</p>\n");
            html.Append("<button type=\"button\" id=\"paddbtn\">").Append(Text(t.OffSheetAdd)).Append("</button></div></div>\n");
        }

        html.Append("<div class=\"bar\"><div class=\"sum\" id=\"psum\"></div><button type=\"button\" id=\"pnext\" disabled>").Append(Text(t.Next)).Append("</button></div>\n");
        html.Append("</div>\n");
    }

    /// <summary>
    /// One row of the picker; the script draws the off-sheet rows with the same shape. A row off the sheet carries
    /// its name in a field rather than as text, so a slip in it is fixed where it is read (owner, 2026-10-26).
    /// </summary>
    /// <param name="html">Where the row goes.</param>
    /// <param name="picker">The list the row is part of — its words and what its rows off the list carry.</param>
    /// <param name="item">The row: a position of the list, or a written line made into one («Д-n»).</param>
    /// <param name="line">The written line the row stands for, with its money and «замість» choice; null for a position of the list.</param>
    private static void Row(StringBuilder html, MiniAppPicker picker, MiniAppPickerItem item, MiniAppPickerLine? line)
    {
        MiniAppPickerTexts t = picker.Texts;
        bool off = line is not null;
        html.Append("<div class=\"row").Append(off ? " off" : string.Empty).Append("\" data-k=\"").Append(Text(item.Key)).Append("\" data-no=\"").Append(Text(item.Number)).Append("\" data-name=\"").Append(Text(item.Name)).Append("\" data-unit=\"").Append(Text(item.Unit)).Append("\" data-step=\"").Append(item.Step.ToString(CultureInfo.InvariantCulture)).Append('"');
        if (item.Quantity > 0)
        {
            html.Append(" data-q=\"").Append(item.Quantity.ToString(CultureInfo.InvariantCulture)).Append('"');
        }

        if (item.Delivered is { } arrived)
        {
            // What is still owed, for the tap that fills the counter (plan/16 §11).
            html.Append(" data-left=\"").Append(Math.Max(0, item.Ordered - arrived).ToString("0.###", CultureInfo.InvariantCulture)).Append('"');
        }

        html.Append('>');
        html.Append("<div class=\"no\">").Append(Text(item.Number)).Append("</div><div class=\"name\">");
        if (off)
        {
            html.Append("<input class=\"oname\" type=\"text\" maxlength=\"300\" autocomplete=\"off\" value=\"").Append(Text(item.Name)).Append("\" aria-label=\"").Append(Text(t.OffName)).Append("\">");
        }
        else
        {
            html.Append(Text(item.Name));
        }

        if (item.Delivered is { } got)
        {
            // «Прийшло 20 із 50 · лишилось 30 →», or «повністю» when nothing is owed (plan/16 §11).
            decimal left = Math.Max(0, item.Ordered - got);
            html.Append("<div class=\"sub\">").Append(Text(string.Format(CultureInfo.InvariantCulture, t.Received, Amount(got), Amount(item.Ordered)))).Append(" · ");
            if (left > 0)
            {
                html.Append("<a class=\"left\" role=\"button\" tabindex=\"0\">").Append(Text(string.Format(CultureInfo.InvariantCulture, t.Left, Amount(left)))).Append("</a>");
            }
            else
            {
                html.Append("<span class=\"out\">").Append(Text(t.Complete)).Append("</span>");
            }

            html.Append("</div>");
        }
        else if (item.Ordered > 0 || item.Exhausted)
        {
            html.Append("<div class=\"sub\">");
            if (item.Ordered > 0)
            {
                html.Append(Text(string.Format(CultureInfo.InvariantCulture, t.Ordered, Amount(item.Ordered), item.Unit)));
            }

            if (item.Exhausted)
            {
                html.Append(item.Ordered > 0 ? " · " : string.Empty).Append("<span class=\"out\">").Append(Text(t.Exhausted)).Append("</span>");
            }

            html.Append("</div>");
        }

        html.Append("</div><div class=\"ctr\"><button type=\"button\" data-d=\"-1\" disabled aria-label=\"−\">−</button><input class=\"qty\" inputmode=\"decimal\" autocomplete=\"off\" placeholder=\"0\" aria-label=\"").Append(Text(item.Name)).Append("\"><button type=\"button\" data-d=\"1\" aria-label=\"+\">+</button><span class=\"unit\">").Append(Text(item.Unit)).Append("</span></div>");
        if (off && picker.TakesMoney)
        {
            html.Append("<div class=\"extra\"><label>").Append(Text(t.Money)).Append("</label><input class=\"money\" type=\"text\" inputmode=\"decimal\" autocomplete=\"off\" placeholder=\"0\"");
            if (line?.SumKop is { } sum)
            {
                html.Append(" value=\"").Append(Text(Amount(sum / 100m))).Append('"');
            }

            html.Append("></div>");
        }

        if (off && picker.TakesInstead)
        {
            html.Append("<div class=\"extra\"><label>").Append(Text(t.Instead)).Append("</label><select class=\"inst\">");
            InsteadOptions(html, picker, line?.InsteadKey);
            html.Append("</select></div>");
        }

        html.Append("</div>\n");
    }

    /// <summary>The «замість» choice: nothing, then every item of the list by number and name.</summary>
    private static void InsteadOptions(StringBuilder html, MiniAppPicker picker, string? chosen)
    {
        html.Append("<option value=\"\">").Append(Text(picker.Texts.InsteadNone)).Append("</option>");
        foreach (MiniAppPickerItem item in picker.Items)
        {
            html.Append("<option value=\"").Append(Text(item.Key)).Append('"').Append(item.Key == chosen ? " selected" : string.Empty).Append('>')
                .Append(Text(item.Number)).Append(". ").Append(Text(item.Name)).Append("</option>");
        }
    }

    /// <summary>
    /// The units counted by a tenth rather than by one — the same list the materials module keeps in
    /// <c>RequestService.StepFor</c>, for the written lines the page draws itself.
    /// </summary>
    private static bool MeasuredUnit(string unit) =>
        unit.Trim().TrimEnd('.').ToLowerInvariant() is "т" or "кг" or "м" or "м2" or "м3" or "м²" or "м³" or "л" or "пм" or "п.м";

    /// <summary>A quantity as people write it: «40», «1,5» — the comma is the sheet's and the foreman's decimal point.</summary>
    private static string Amount(decimal value) =>
        (value == decimal.Truncate(value) ? ((long)value).ToString(CultureInfo.InvariantCulture) : value.ToString("0.###", CultureInfo.InvariantCulture))
            .Replace('.', ',');

    /// <summary>
    /// The form. Every field is a plain control with its key as the name, so the script can read the values back
    /// without knowing the form; what is required is marked on the control and checked once more on the server. The
    /// submit is the button under the form, and it answers into the chat with <c>sendData</c> wherever the page runs
    /// inside Telegram (2026-10-07: until then it was Telegram's main button, shown only when the page had init data —
    /// and a page opened from the bottom keyboard, the only kind that may send, never has any, so neither button sent).
    /// </summary>
    private static void Form(StringBuilder html, MiniAppForm form)
    {
        html.Append("<form id=\"f\" data-id=\"").Append(Text(form.Id)).Append("\" data-required=\"").Append(Text(form.Required)).Append("\" novalidate>\n");
        foreach (MiniAppField field in form.Fields)
        {
            if (field.Kind == MiniAppFieldKind.Section)
            {
                // A heading, not a field: no name, no value, and the script that reads the form never sees it.
                html.Append("<div class=\"section\"><h2>").Append(Text(field.Label)).Append("</h2>");
                if (field.Hint is { Length: > 0 } about)
                {
                    html.Append("<p class=\"hint\">").Append(Text(about)).Append("</p>");
                }

                html.Append("</div>\n");
                continue;
            }

            string key = Text(field.Key);
            html.Append("<div class=\"field").Append(field.Kind == MiniAppFieldKind.Hidden ? " hidden" : string.Empty).Append("\" data-k=\"").Append(key).Append("\" data-kind=\"").Append(Text(field.Kind.ToString().ToLowerInvariant())).Append('"');
            if (field.Required)
            {
                html.Append(" data-req=\"1\"");
            }

            html.Append(">\n");
            switch (field.Kind)
            {
                case MiniAppFieldKind.Text:
                case MiniAppFieldKind.Phone:
                case MiniAppFieldKind.Number:
                    html.Append("<label for=\"").Append(key).Append("\">").Append(Text(field.Label)).Append("</label>\n");
                    html.Append("<input id=\"").Append(key).Append("\" name=\"").Append(key).Append('"')
                        .Append(field.Kind switch
                        {
                            MiniAppFieldKind.Phone => " type=\"tel\" inputmode=\"tel\" autocomplete=\"tel\"",
                            MiniAppFieldKind.Number => " type=\"text\" inputmode=\"decimal\" autocomplete=\"off\"",
                            _ => " type=\"text\"",
                        })
                        .Append(" value=\"").Append(Text(field.Value ?? string.Empty)).Append("\">\n");
                    break;
                case MiniAppFieldKind.Choice:
                    html.Append("<label for=\"").Append(key).Append("\">").Append(Text(field.Label)).Append("</label>\n");
                    html.Append("<select id=\"").Append(key).Append("\" name=\"").Append(key).Append("\">\n");
                    foreach (MiniAppOption option in field.Options)
                    {
                        html.Append("<option value=\"").Append(Text(option.Value)).Append('"');
                        if (string.Equals(option.Value, field.Value, StringComparison.Ordinal))
                        {
                            html.Append(" selected");
                        }

                        html.Append('>').Append(Text(option.Caption)).Append("</option>\n");
                    }

                    html.Append("</select>\n");
                    break;
                case MiniAppFieldKind.Ticks:
                    html.Append("<div class=\"label\">").Append(Text(field.Label)).Append("</div>\n<div class=\"ticks\">\n");
                    foreach (MiniAppOption option in field.Options)
                    {
                        html.Append("<label class=\"tick\"><input type=\"checkbox\" name=\"").Append(key).Append("\" value=\"").Append(Text(option.Value)).Append('"');
                        if (field.Values.Contains(option.Value, StringComparer.Ordinal))
                        {
                            html.Append(" checked");
                        }

                        html.Append("> <span>").Append(Text(option.Caption)).Append("</span></label>\n");
                    }

                    html.Append("</div>\n");
                    break;
                case MiniAppFieldKind.Hidden:
                    html.Append("<input type=\"hidden\" name=\"").Append(key).Append("\" value=\"").Append(Text(field.Value ?? string.Empty)).Append("\">\n");
                    break;
                case MiniAppFieldKind.Toggle:
                    html.Append("<label class=\"tick\"><input type=\"checkbox\" name=\"").Append(key).Append("\" value=\"1\"");
                    if (field.Value is "1" or "true")
                    {
                        html.Append(" checked");
                    }

                    html.Append("> <span>").Append(Text(field.Label)).Append("</span></label>\n");
                    break;
                default:
                    break;
            }

            if (field.Hint is { Length: > 0 } hint)
            {
                html.Append("<p class=\"hint\">").Append(Text(hint)).Append("</p>\n");
            }

            html.Append("<p class=\"error\"></p>\n</div>\n");
        }

        html.Append("<button type=\"submit\" class=\"submit\">").Append(Text(form.Submit)).Append("</button>\n</form>\n");
    }

    /// <summary>A number the browser can compare; anything else sorts as its text, which is what a date already is.</summary>
    private static string Sortable(object value) =>
        value switch
        {
            decimal number => number.ToString(CultureInfo.InvariantCulture),
            double number => number.ToString(CultureInfo.InvariantCulture),
            long number => number.ToString(CultureInfo.InvariantCulture),
            int number => number.ToString(CultureInfo.InvariantCulture),
            DateTimeOffset moment => moment.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            DateOnly day => day.DayNumber.ToString(CultureInfo.InvariantCulture),
            _ => string.Empty,
        };

    /// <summary>
    /// The encoder every value goes through. It is <see cref="UnicodeRanges.All"/> rather than the default, which
    /// allows Basic Latin only: on a default encoder every Cyrillic letter of a Ukrainian page comes out as
    /// <c>&amp;#x417;</c>, which is four times the bytes and unreadable in a diff, for no safety at all — the
    /// characters that matter (<c>&lt; &gt; &amp; " '</c>) are escaped either way, and the page is UTF-8.
    /// </summary>
    private static readonly HtmlEncoder Encoder = HtmlEncoder.Create(UnicodeRanges.All);

    /// <summary>
    /// The one way a value reaches the markup. A route goes through it too: routes are built from
    /// <c>MiniAppRoutes</c> and carry nothing but ASCII letters, digits, <c>/</c>, <c>?</c>, <c>=</c> and a number,
    /// none of which HTML encoding touches — and if that ever stops being true, the encoder is already there.
    /// </summary>
    private static string Text(string value) => Encoder.Encode(value);

    /// <summary>
    /// Telegram's theme variables with a readable fallback for every one, because the app is also opened in a plain
    /// browser — by a developer, or by somebody who followed a link — and a page of white on white is not a page.
    /// </summary>
    private const string Style = """
        :root{--bg:var(--tg-theme-bg-color,#fff);--fg:var(--tg-theme-text-color,#000);--hint:var(--tg-theme-hint-color,#707579);--link:var(--tg-theme-link-color,#2481cc);--button:var(--tg-theme-button-color,#2481cc);--button-fg:var(--tg-theme-button-text-color,#fff);--secondary:var(--tg-theme-secondary-bg-color,#f4f4f5)}
        *{box-sizing:border-box}
        body{margin:0;padding:16px;background:var(--bg);color:var(--fg);font:15px/1.45 -apple-system,BlinkMacSystemFont,"Segoe UI",Roboto,sans-serif;-webkit-text-size-adjust:100%}
        main{max-width:900px;margin:0 auto}
        h1{font-size:19px;font-weight:600;margin:0 0 4px}
        .lead{color:var(--hint);margin:0 0 16px}
        .empty{color:var(--hint);padding:24px 0;text-align:center}
        .note{color:var(--hint);font-size:13px;margin:12px 0 0}
        .pages{color:var(--hint);font-size:13px;text-align:center;margin:12px 0 0}
        .scroll{overflow-x:auto;-webkit-overflow-scrolling:touch;margin:0 -16px;padding:0 16px}
        table{border-collapse:collapse;width:100%;font-size:14px}
        th,td{padding:8px 10px;text-align:left;white-space:nowrap;border-bottom:1px solid var(--secondary)}
        th{position:sticky;top:0;background:var(--bg);font-weight:600;cursor:pointer;user-select:none}
        th:after{content:"";opacity:.4;padding-left:4px}
        th[data-s="1"]:after{content:"▲";opacity:1}
        th[data-s="-1"]:after{content:"▼";opacity:1}
        td.n,th.n{text-align:right;font-variant-numeric:tabular-nums}
        tfoot td{font-weight:600;border-top:2px solid var(--secondary);border-bottom:none}
        tbody tr:nth-child(2n){background:var(--secondary)}
        tr.go{cursor:pointer}
        td.e,th.e{width:1%;text-align:center}
        td.e a{text-decoration:none}
        nav{display:flex;flex-direction:column;gap:8px;margin-top:20px}
        nav a,nav button{display:block;padding:12px 14px;border-radius:10px;background:var(--secondary);color:var(--link);text-decoration:none;font:inherit;border:0;text-align:left;cursor:pointer;width:100%}
        nav button.close{background:var(--button);color:var(--button-fg)}
        nav a.dl{background:var(--button);color:var(--button-fg);font-weight:600}
        section{margin-top:20px}
        section h2{font-size:16px;font-weight:600;margin:0 0 8px}
        dl{display:grid;grid-template-columns:1fr auto;gap:6px 12px;margin:0 0 12px;font-size:14px}
        dt{color:var(--hint)}
        dd{margin:0;text-align:right;font-variant-numeric:tabular-nums;font-weight:600}
        form{display:flex;flex-direction:column;gap:14px;margin-top:8px}
        .field label,.field .label{display:block;font-size:13px;color:var(--hint);margin-bottom:4px}
        .field input[type=text],.field input[type=tel],.field select{width:100%;padding:11px 12px;border:1px solid var(--secondary);border-radius:10px;background:var(--secondary);color:var(--fg);font:inherit}
        .field input:focus,.field select:focus{outline:2px solid var(--button);border-color:transparent}
        .ticks{display:flex;flex-direction:column;gap:6px}
        .tick{display:flex;align-items:center;gap:10px;padding:10px 12px;border-radius:10px;background:var(--secondary);color:var(--fg);font-size:15px;margin:0}
        .tick input{width:20px;height:20px;margin:0;accent-color:var(--button)}
        .hint{color:var(--hint);font-size:12px;margin:4px 0 0}
        .error{color:#d33;font-size:12px;margin:4px 0 0;min-height:0}
        .error:empty{display:none}
        .field.bad input,.field.bad select{outline:2px solid #d33}
        .field.hidden{display:none}
        .section{border-top:1px solid var(--secondary);padding-top:12px;margin-top:4px}
        .section h2{font-size:16px;font-weight:600;margin:0}
        button.submit{padding:13px 14px;border-radius:10px;background:var(--button);color:var(--button-fg);font:inherit;font-weight:600;border:0;cursor:pointer}
        .search{display:flex;gap:8px;position:sticky;top:0;background:var(--bg);padding:4px 0 10px;z-index:2}
        .search input,.search select{padding:10px 12px;border:1px solid var(--secondary);border-radius:10px;background:var(--secondary);color:var(--fg);font:inherit;min-width:0}
        .search input{flex:1}
        .search select{flex:0 0 auto;max-width:44%}
        .search input:focus,.search select:focus,.qty:focus{outline:2px solid var(--button);border-color:transparent}
        .found{color:var(--hint);font-size:12px;margin:-4px 0 8px}
        .found:empty{display:none}
        .tbl+.tbl,section .tbl{margin-top:4px}
        tr[hidden]{display:none}
        mark{background:color-mix(in srgb,var(--button) 25%,transparent);color:inherit;border-radius:3px;padding:0 1px}
        .chips{display:flex;gap:6px;overflow-x:auto;-webkit-overflow-scrolling:touch;padding-bottom:10px;margin:0 -16px;padding-left:16px;padding-right:16px}
        .chips span{color:var(--hint);font-size:12px;white-space:nowrap;align-self:center}
        .chip{white-space:nowrap;padding:7px 12px;border-radius:16px;background:var(--secondary);color:var(--link);border:0;font:inherit;font-size:13px;cursor:pointer}
        .rows{margin:0 -16px}
        .row{display:grid;grid-template-columns:34px 1fr auto;gap:10px;align-items:center;padding:10px 16px;border-bottom:1px solid var(--secondary)}
        .row.on{background:color-mix(in srgb,var(--button) 9%,var(--bg))}
        .row .no{color:var(--hint);font-size:13px;font-variant-numeric:tabular-nums;text-align:right}
        .row.off .no{font-size:11px}
        .row .name{font-size:15px;line-height:1.3;min-width:0;overflow-wrap:anywhere}
        .row .sub{color:var(--hint);font-size:12.5px;margin-top:2px}
        .row .sub .out{color:#c47a00}
        .group{color:var(--hint);font-size:12px;text-transform:uppercase;letter-spacing:.04em;padding:12px 16px 4px;border-bottom:1px solid var(--secondary)}
        .ctr{display:flex;align-items:center;gap:4px}
        .ctr button{width:34px;height:34px;border-radius:50%;border:1.5px solid var(--button);background:transparent;color:var(--button);font:inherit;font-size:20px;line-height:1;cursor:pointer;padding:0}
        .ctr button:disabled{opacity:.3;cursor:default}
        .qty{width:58px;height:34px;text-align:center;border:1px solid var(--secondary);border-radius:8px;background:var(--secondary);color:var(--fg);font:inherit;font-variant-numeric:tabular-nums}
        .qty.bad{outline:2px solid #d33;border-color:transparent}
        .unit{color:var(--hint);font-size:12px;width:36px;text-align:left;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
        .add{margin:12px -16px 0;background:var(--secondary);padding:12px 16px}
        .addform .field{margin-top:10px}
        .addform .field input[type=text],.addform .field select{background:var(--bg)}
        .addform .two{display:grid;grid-template-columns:1fr 140px;gap:10px}
        .row .extra{grid-column:2/4;display:flex;align-items:center;gap:8px}
        .row .extra label{color:var(--hint);font-size:12.5px;white-space:nowrap}
        .row .extra input,.row .extra select{flex:1;min-width:0;padding:6px 10px;border:1px solid var(--secondary);border-radius:8px;background:var(--bg);color:var(--fg);font:inherit}
        .row .extra input{text-align:right;max-width:140px}
        .row .extra input.bad{outline:2px solid #d33;border-color:transparent}
        .sub .left{color:var(--link);text-decoration:none;cursor:pointer}
        .oname{width:100%;padding:0 0 1px;border:0;border-bottom:1px dashed var(--hint);background:transparent;color:var(--fg);font:inherit;border-radius:0}
        .oname:focus{outline:0;border-bottom:2px solid var(--button)}
        .oname.bad{border-bottom:2px solid #d33}
        .add a{color:var(--link);text-decoration:none;font-weight:600;cursor:pointer}
        .add .hint{margin:8px 0 0}
        .add button{margin-top:12px;padding:9px 14px;border-radius:10px;background:var(--button);color:var(--button-fg);border:0;font:inherit;font-weight:600;cursor:pointer}
        .bar{position:sticky;bottom:0;background:var(--bg);border-top:1px solid var(--secondary);margin:12px -16px 0;padding:10px 16px calc(10px + env(safe-area-inset-bottom,0px));display:flex;gap:8px;align-items:center}
        .bar .sum{flex:1;font-size:13px;color:var(--hint)}
        .bar .sum b{color:var(--fg);font-weight:600}
        .bar button{padding:12px 18px;border-radius:10px;background:var(--button);color:var(--button-fg);border:0;font:inherit;font-weight:600;cursor:pointer}
        .bar button:disabled{opacity:.45}
        [hidden]{display:none!important}
        @media(max-width:600px){body{padding:12px}th,td{padding:7px 8px;font-size:13px}.chips,.rows,.add,.bar{margin-left:-12px;margin-right:-12px}.chips{padding-left:12px;padding-right:12px}.row,.group,.add,.bar{padding-left:12px;padding-right:12px}}
        """;

    /// <summary>
    /// The whole of the client: tell Telegram we are ready, wire its back button, close on the close button, and sort
    /// a column when its header is pressed. Nothing here talks to the server — a page is a page, and the next one is
    /// a link.
    /// </summary>
    private const string Script = """
        (function(){
          var tg = window.Telegram && window.Telegram.WebApp;
          if (tg) {
            tg.ready();
            tg.expand();
            if (history.length > 1) { tg.BackButton.show(); tg.BackButton.onClick(function(){ history.back(); }); }
          }
          // A download: Telegram saves the file itself (Bot API 8.0, downloadFile) from the signed address the link
          // carries; an older client or a plain browser follows the link, and the address lets it in the same way.
          document.querySelectorAll('nav a.dl').forEach(function(link){
            link.addEventListener('click', function(event){
              if (tg && typeof tg.downloadFile === 'function' && tg.isVersionAtLeast && tg.isVersionAtLeast('8.0')) {
                event.preventDefault();
                tg.downloadFile({ url: link.href, file_name: link.dataset.name });
              }
            });
          });
          document.querySelectorAll('nav button.close').forEach(function(button){
            button.addEventListener('click', function(){ if (tg) { tg.close(); } else { history.back(); } });
          });
          var form = document.getElementById('f');
          if (form) {
            var read = function(){
              var values = {}, ok = true;
              form.querySelectorAll('.field').forEach(function(field){
                var key = field.dataset.k, kind = field.dataset.kind, value;
                field.classList.remove('bad'); field.querySelector('.error').textContent = '';
                if (kind === 'ticks') {
                  value = Array.prototype.map.call(field.querySelectorAll('input:checked'), function(box){ return box.value; });
                } else if (kind === 'toggle') {
                  value = !!field.querySelector('input').checked;
                } else {
                  value = field.querySelector('input,select').value.trim();
                }
                if (field.dataset.req === '1' && (value === '' || (Array.isArray(value) && value.length === 0))) {
                  ok = false; field.classList.add('bad'); field.querySelector('.error').textContent = form.dataset.required;
                }
                values[key] = value;
              });
              return ok ? JSON.stringify({ form: form.dataset.id, values: values }) : null;
            };
            // Inside Telegram whatever launched it: a page opened from the bottom keyboard — the only launch that
            // may answer into the chat — has no init data at all, so init data cannot be what this asks. Outside
            // Telegram the script still loads and calls its platform "unknown".
            var inTelegram = !!(tg && tg.platform && tg.platform !== 'unknown');
            var send = function(){
              var data = read();
              if (data === null) { var bad = form.querySelector('.field.bad'); if (bad) { bad.scrollIntoView({ block: 'center' }); } return; }
              if (inTelegram) { tg.sendData(data); }
            };
            form.addEventListener('submit', function(event){ event.preventDefault(); send(); });
          }
          var say = function(template, a, b){ return template.replace('{0}', a).replace('{1}', b); };
          // Every table: rows that are links, headers that sort, and the search over it (2026-10-22) — all on the
          // phone, over the rows the page carries; nothing here asks the server.
          document.querySelectorAll('.tbl').forEach(function(block){
            var table = block.querySelector('table'), input = block.querySelector('input.q'), field = block.querySelector('select.qf'), found = block.querySelector('.found');
            var all = Array.prototype.slice.call(table.tBodies[0].rows);
            table.querySelectorAll('tr.go').forEach(function(row){
              row.addEventListener('click', function(event){ if (event.target.tagName !== 'A') { location.href = row.dataset.href; } });
            });
            table.querySelectorAll('th').forEach(function(header){
              header.addEventListener('click', function(){
                var column = +header.dataset.c;
                var direction = header.dataset.s === '1' ? -1 : 1;
                table.querySelectorAll('th').forEach(function(other){ other.removeAttribute('data-s'); });
                header.dataset.s = String(direction);
                var body = table.tBodies[0];
                var rows = Array.prototype.slice.call(body.rows);
                rows.sort(function(left, right){
                  var a = left.cells[column], b = right.cells[column];
                  var x = a.dataset.v, y = b.dataset.v;
                  if (x !== undefined && y !== undefined) { return (parseFloat(x) - parseFloat(y)) * direction; }
                  return a.textContent.localeCompare(b.textContent, undefined, {numeric:true}) * direction;
                });
                rows.forEach(function(row){ body.appendChild(row); });
              });
            });
            if (!input) { return; }
            var filter = function(){
              var q = input.value.trim().toLowerCase(), column = +field.value, n = 0;
              all.forEach(function(row){
                Array.prototype.forEach.call(row.cells, function(cell){ if (cell.querySelector('mark')) { cell.textContent = cell.textContent; } });
                var cells = column < 0 ? Array.prototype.slice.call(row.cells) : [row.cells[column]];
                var hit = !q || cells.some(function(cell){ return cell && cell.textContent.toLowerCase().indexOf(q) >= 0; });
                row.hidden = !hit; if (hit) { n++; }
                if (hit && q) { cells.forEach(function(cell){
                  if (!cell || cell.children.length) { return; }
                  var text = cell.textContent, at = text.toLowerCase().indexOf(q); if (at < 0) { return; }
                  cell.textContent = ''; cell.appendChild(document.createTextNode(text.slice(0, at)));
                  var mark = document.createElement('mark'); mark.textContent = text.slice(at, at + q.length); cell.appendChild(mark);
                  cell.appendChild(document.createTextNode(text.slice(at + q.length)));
                }); }
              });
              found.textContent = q ? say(found.dataset.t, n, all.length) : '';
            };
            input.addEventListener('input', filter);
            field.addEventListener('change', filter);
          });

          // The picker (2026-10-22): counters, the search, the chips, the box for what the sheet does not have, and
          // the bar that sends {form, values:{sheet, off}} into the chat exactly as a form does.
          var pk = document.getElementById('pk');
          if (!pk) { return; }
          var decimal = (document.documentElement.lang || 'uk').indexOf('en') === 0 ? '.' : ',';
          var fmt = function(v){ return String(Math.round(v * 1000) / 1000).replace('.', decimal); };
          var rows = document.getElementById('prows'), qty = {}, max = +pk.dataset.max || 50;
          var every = function(){ return Array.prototype.slice.call(rows.querySelectorAll('.row')); };
          var offCount = rows.querySelectorAll('.row.off').length;
          var measured = ['т','кг','м','м2','м3','м²','м³','л','пм','п.м'];
          var chosen = function(){ return every().filter(function(row){ return qty[row.dataset.k] > 0; }); };
          // A name: something with a letter or a digit in it, two characters at least, within the column.
          var goodName = function(v){ v = v.trim(); return v.length >= 2 && v.length <= 300 && /[\p{L}\d]/u.test(v); };
          // Money as a person writes it («1 240,50») to kopecks: null when empty, NaN when it is not money.
          var kop = function(v){ v = String(v || '').replace(/\s/g, '').replace(',', '.'); if (v === '') { return null; } return /^\d{1,9}(\.\d{1,2})?$/.test(v) ? Math.round(parseFloat(v) * 100) : NaN; };
          var takesMoney = pk.dataset.money === '1', takesInstead = pk.dataset.instead === '1';
          var paint = function(row){
            var v = qty[row.dataset.k] || 0, input = row.querySelector('.qty');
            row.classList.toggle('on', v > 0);
            if (document.activeElement !== input) { input.value = v ? fmt(v) : ''; }
            input.classList.remove('bad');
            row.querySelector('button[data-d="-1"]').disabled = v <= 0;
          };
          var summary = function(){
            var n = chosen().length;
            document.getElementById('psum').innerHTML = n ? say(pk.dataset.chosen, '<b>' + n + '</b>', '') : pk.dataset.none;
            document.getElementById('pnext').disabled = n === 0;
          };
          var wire = function(row){
            var step = parseFloat(row.dataset.step) || 1, input = row.querySelector('.qty');
            row.querySelectorAll('button[data-d]').forEach(function(button){
              button.addEventListener('click', function(){
                var n = Math.max(0, Math.round(((qty[row.dataset.k] || 0) + (+button.dataset.d) * step) * 1000) / 1000);
                if (n > 0 && !(qty[row.dataset.k] > 0) && chosen().length >= max) { input.classList.add('bad'); input.placeholder = say(pk.dataset.toomany, max, ''); return; }
                qty[row.dataset.k] = n; paint(row); summary();
              });
            });
            var read = function(){
              var raw = input.value.trim().replace(',', '.');
              if (raw === '') { qty[row.dataset.k] = 0; paint(row); summary(); return; }
              var n = parseFloat(raw);
              // A number, not below zero, not above a million; a thing counted in pieces takes whole ones only.
              if (isNaN(n) || n < 0 || n > 1000000 || !/^\d+(\.\d+)?$/.test(raw) || (step === 1 && n !== Math.round(n))) { input.classList.add('bad'); input.title = pk.dataset.badqty; return; }
              if (n > 0 && !(qty[row.dataset.k] > 0) && chosen().length >= max) { input.classList.add('bad'); input.value = ''; input.placeholder = say(pk.dataset.toomany, max, ''); return; }
              qty[row.dataset.k] = step === 1 ? Math.round(n) : Math.round(n * 1000) / 1000; paint(row); summary();
            };
            input.addEventListener('change', read);
            input.addEventListener('blur', read);
            input.addEventListener('focus', function(){ input.select(); });
            // A row off the sheet: its name is a field, and a slip is fixed there; a name emptied is put back.
            var name = row.querySelector('.oname');
            if (name) {
              name.addEventListener('input', function(){ name.classList.toggle('bad', !goodName(name.value)); });
              name.addEventListener('blur', function(){
                var v = name.value.trim().replace(/\s+/g, ' ');
                if (goodName(v)) { row.dataset.name = v; name.value = v; } else { name.value = row.dataset.name; }
                name.classList.remove('bad');
              });
            }
            // «лишилось N →»: what is still owed goes into the counter (plan/16 §11).
            var left = row.querySelector('.left');
            if (left) {
              var fill = function(){ var n = parseFloat(row.dataset.left) || 0; if (n > 0) { qty[row.dataset.k] = n; paint(row); summary(); } };
              left.addEventListener('click', fill);
              left.addEventListener('keydown', function(event){ if (event.key === 'Enter' || event.key === ' ') { event.preventDefault(); fill(); } });
            }
            // The line's money, checked where it is typed; it travels with the line when the page sends.
            var money = row.querySelector('.money');
            if (money) {
              money.addEventListener('blur', function(){ var k = kop(money.value); money.classList.toggle('bad', k !== k); money.title = k !== k ? pk.dataset.badmoney : ''; });
              money.addEventListener('input', function(){ money.classList.remove('bad'); });
            }
            if (row.dataset.q) { qty[row.dataset.k] = parseFloat(row.dataset.q) || 0; }
            paint(row);
          };
          every().forEach(wire);
          summary();
          var search = function(){
            var q = document.getElementById('pq').value.trim().toLowerCase(), field = document.getElementById('pf').value, shown = 0, total = 0;
            every().forEach(function(row){
              var hay = (field === 'no' ? row.dataset.no : field === 'name' ? row.dataset.name : row.dataset.no + ' ' + row.dataset.name).toLowerCase();
              var hit = !q || hay.indexOf(q) >= 0 || qty[row.dataset.k] > 0;
              row.hidden = !hit; total++; if (hit) { shown++; }
            });
            document.getElementById('pfound').textContent = q ? say(pk.dataset.found, shown, total) : '';
            document.getElementById('pnothing').hidden = shown > 0;
          };
          document.getElementById('pq').addEventListener('input', search);
          document.getElementById('pf').addEventListener('change', search);
          pk.querySelectorAll('.chip').forEach(function(chip){
            chip.addEventListener('click', function(){
              var row = rows.querySelector('.row[data-k="' + chip.dataset.go + '"]'); if (!row) { return; }
              row.querySelector('button[data-d="1"]').click();
              row.scrollIntoView({ block: 'center' });
            });
          });
          var link = document.getElementById('paddlink'), box = document.getElementById('paddbox');
          if (link) {
            var fName = document.getElementById('pname'), fQty = document.getElementById('pqty'), fUnit = document.getElementById('punit');
            var fMoney = document.getElementById('pmoney'), fInstead = document.getElementById('pinstead');
            var toggle = function(){ box.hidden = !box.hidden; if (!box.hidden) { fName.focus(); } };
            link.addEventListener('click', toggle);
            link.addEventListener('keydown', function(event){ if (event.key === 'Enter' || event.key === ' ') { event.preventDefault(); toggle(); } });
            var tell = function(input, text){ var field = input.closest('.field'); field.classList.toggle('bad', !!text); field.querySelector('.error').textContent = text || ''; };
            [fName, fQty, fMoney].forEach(function(input){ if (input) { input.addEventListener('input', function(){ tell(input, ''); }); } });
            fQty.addEventListener('keydown', function(event){ if (event.key === 'Enter') { event.preventDefault(); document.getElementById('paddbtn').click(); } });
            document.getElementById('paddbtn').addEventListener('click', function(){
              // The form, checked here so the person sees which field is wrong: a name with something in it; a
              // quantity that is a number above zero and not above a million, whole for a thing counted in pieces.
              var name = fName.value.trim().replace(/\s+/g, ' '), unit = fUnit.value || '';
              var raw = fQty.value.trim().replace(',', '.'), amount = /^\d+(\.\d+)?$/.test(raw) ? parseFloat(raw) : NaN;
              var step = measured.indexOf(unit.replace(/\.$/, '').toLowerCase()) >= 0 ? 0.1 : 1;
              var okName = goodName(name), okQty = amount > 0 && amount <= 1000000 && (step < 1 || amount === Math.floor(amount));
              var money = fMoney ? kop(fMoney.value) : null, okMoney = money === null || money === money;
              tell(fName, okName ? '' : pk.dataset.badname);
              tell(fQty, okQty ? '' : (amount > 0 && step === 1 ? say(pk.dataset.whole, unit, '') : pk.dataset.badqty));
              if (fMoney) { tell(fMoney, okMoney ? '' : pk.dataset.badmoney); }
              if (!okName || !okQty || !okMoney) { (okName ? (okQty ? fMoney : fQty) : fName).focus(); return; }
              if (chosen().length >= max) { tell(fName, say(pk.dataset.toomany, max, '')); return; }
              var group = rows.querySelector('.group.offg');
              if (!group) { group = document.createElement('div'); group.className = 'group offg'; group.textContent = pk.dataset.off; rows.appendChild(group); }
              offCount++;
              var key = 'off' + offCount;
              var row = document.createElement('div');
              row.className = 'row off'; row.dataset.k = key; row.dataset.no = 'Д-' + offCount; row.dataset.name = name; row.dataset.unit = unit; row.dataset.step = String(step);
              row.innerHTML = '<div class="no"></div><div class="name"><input class="oname" type="text" maxlength="300" autocomplete="off"></div><div class="ctr"><button type="button" data-d="-1" aria-label="−">−</button><input class="qty" inputmode="decimal" autocomplete="off" placeholder="0"><button type="button" data-d="1" aria-label="+">+</button><span class="unit"></span></div>';
              row.querySelector('.no').textContent = row.dataset.no;
              row.querySelector('.oname').value = name; row.querySelector('.oname').setAttribute('aria-label', fName.labels[0].textContent);
              row.querySelector('.unit').textContent = unit;
              if (takesMoney) {
                var extra = document.createElement('div'); extra.className = 'extra';
                extra.innerHTML = '<label></label><input class="money" type="text" inputmode="decimal" autocomplete="off" placeholder="0">';
                extra.querySelector('label').textContent = pk.dataset.moneylabel; extra.querySelector('input').value = fMoney.value.trim();
                row.appendChild(extra);
              }
              if (takesInstead) {
                var choice = document.createElement('div'); choice.className = 'extra';
                choice.innerHTML = '<label></label><select class="inst"></select>';
                choice.querySelector('label').textContent = pk.dataset.insteadlabel;
                choice.querySelector('select').innerHTML = fInstead.innerHTML; choice.querySelector('select').value = fInstead.value;
                row.appendChild(choice);
              }
              rows.appendChild(row);
              qty[key] = step === 1 ? Math.round(amount) : Math.round(amount * 1000) / 1000; wire(row);
              fName.value = ''; fQty.value = ''; fUnit.selectedIndex = 0; if (fMoney) { fMoney.value = ''; } if (fInstead) { fInstead.value = ''; } summary(); search();
              row.scrollIntoView({ block: 'nearest' }); fName.focus();
            });
          }
          document.getElementById('pnext').addEventListener('click', function(){
            var sheet = [], off = [];
            var badMoney = false;
            chosen().forEach(function(row){
              if (row.classList.contains('off')) {
                var line = row.dataset.name + ' ' + fmt(qty[row.dataset.k]).replace(decimal, ',') + (row.dataset.unit ? ' ' + row.dataset.unit : '');
                if (takesMoney || takesInstead) {
                  // «name qty unit», a tab, the money in kopecks, a tab, the «замість» key — empty where not given.
                  var field = row.querySelector('.money'), sum = field ? kop(field.value) : null, inst = row.querySelector('.inst');
                  if (sum !== sum) { badMoney = true; field.classList.add('bad'); }
                  line += '\t' + (sum === null || sum !== sum ? '' : String(sum)) + '\t' + (inst ? inst.value : '');
                }
                off.push(line);
              }
              else { sheet.push(row.dataset.k + ':' + String(qty[row.dataset.k])); }
            });
            if (badMoney) { document.getElementById('psum').textContent = pk.dataset.badmoney; return; }
            var data = JSON.stringify({ form: pk.dataset.id, values: { sheet: sheet.join(';'), off: off.join('\n') } });
            // Telegram carries 4096 bytes in sendData; the step refuses more, so the page says so before sending.
            if (new TextEncoder().encode(data).length > 4000) { document.getElementById('psum').textContent = pk.dataset.toolong; return; }
            var inside = !!(tg && tg.platform && tg.platform !== 'unknown');
            if (inside) { tg.sendData(data); }
          });
        })();
        """;
}
