using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Ai;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.Configuration;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Approvals;
using IBK.Bots.Core.Localization;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Flows;
using IBK.Bots.Testing.Database;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace IBK.Bots.Materials.Tests.Flows;

/// <summary>
/// «✏️ Виправити» on a delivery card (plan/17 §10, 2026-10-07): the estimator answers for every line — the ❓ the model
/// could not place, a quantity or a price it misread, a line it missed, a line not to be counted — on the Mini App form,
/// and the chat shows what will be posted before «✅ Провести» is one decision. The form's values are claims, checked
/// where they are read; nothing is written before the decision.
/// </summary>
public sealed class DeliveryCorrectionTests
{
    [DatabaseFact]
    public async Task TheEstimatorAnswersAQuestionOnTheFormAndThePostingCountsItAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheEstimatorAnswersAQuestionOnTheFormAndThePostingCountsItAsync));
        await bot.SheetAsync(bot.Site, ("1", "Суміш будівельна М150", "мішок", 200));
        Request request = await bot.OrderedAsync("1 20");
        bot.Model.Respond("""{"verdicts":[]}""");
        bot.Reader.Reads("РН-1", null, "Будпостач", 100_00, ("Сух.суміш тип А", "мішок", 20, 5_00, 100_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);
        (Delivery delivery, Approval approval) = await PendingAsync(bot);
        DeliveryLine line = Assert.Single(delivery.Lines);
        Assert.True(line.NeedsAnswer);

        // ✅ is refused while the ❓ is open, and the refusal points at ✏️.
        Result<Approval> refused = await bot.Approvals.DecideAsync(approval.Id, new ApprovalDecision(ItemVerdicts.Approve), bot.Office.Id);
        Assert.Equal(bot.Text("materials.review.open_questions", "1"), refused.Error!.Detail);

        // ✏️ opens the correction; the form is answered into the chat.
        Assert.Null(await bot.TapAsAsync(ApprovalCallbacks.Correct(approval.Id), MaterialsHarness.OfficeAccount));
        Assert.Contains(bot.Text("materials.correction.what", delivery.PublicId), bot.MessagesTo(MaterialsHarness.OfficeAccount)[^1], StringComparison.Ordinal);
        await bot.SendFormAsAsync(MaterialsHarness.OfficeAccount, DeliveryCorrectionFlow.FormId, new Dictionary<string, object>
        {
            ["d"] = Id(delivery.Id),
            ["l1"] = Id(line.Id),
            ["r1"] = Id(request.Items[0].Id),
            ["s1"] = true,
            ["q1"] = "20",
            ["p1"] = "5,00",
            ["c"] = string.Empty,
        });

        // What will be posted, before anything is: the line, where it goes, that it is an analogue.
        string review = bot.MessagesTo(MaterialsHarness.OfficeAccount)[^1];
        Assert.Contains(bot.Text("materials.correction.review", delivery.PublicId), review, StringComparison.Ordinal);
        Assert.Contains(request.PublicId + " · " + request.Items[0].Name + bot.Text("materials.correction.substitution"), review, StringComparison.Ordinal);
        Assert.True((await bot.Approvals.FindAsync(approval.Id))!.IsOpen);
        Assert.Equal(0m, await bot.DeliveredAsync(request.Items[0].Id));

        await bot.SendAsAsync(bot.Text("materials.correction.confirm"), MaterialsHarness.OfficeAccount);

        Approval decided = (await bot.Approvals.FindAsync(approval.Id))!;
        Assert.Equal((ApprovalStatuses.Corrected, (long?)bot.Office.Id), (decided.Status, decided.DecidedBy));
        Assert.Equal(20m, await bot.DeliveredAsync(request.Items[0].Id));
        DeliveryLine posted = Assert.Single((await bot.DeliveryStore.FindAsync(delivery.Id, CancellationToken.None))!.Lines);
        Assert.Equal((DeliveryLineStatuses.Posted, MatchKinds.Manual, true), (posted.Status, posted.MatchKind, posted.IsSubstitution));
        Assert.Contains(bot.MessagesTo(MaterialsHarness.OfficeAccount), message => message.Contains(bot.Text("materials.correction.done.corrected", delivery.PublicId), StringComparison.Ordinal));

        // The question is closed with the answer, and the analogue is remembered for next time.
        Assert.Equal(0, await bot.CountAsync("SELECT count(*) FROM materials.questions WHERE status = 'open'"));
        Assert.Equal(1, await bot.CountAsync("SELECT count(*) FROM materials.substitutions"));
    }

    [DatabaseFact]
    public async Task TheFormChangesAQuantityAndAPriceAndAddsALineTheModelMissedAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheFormChangesAQuantityAndAPriceAndAddsALineTheModelMissedAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100), ("2", "Пісок річковий", "т", 50));
        Request request = await bot.OrderedAsync("1 20. 2 5");
        bot.Reader.Reads("РН-2", null, "Будпостач", 100_00, ("Цемент М500", "мішок", 20, 5_00, 100_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);
        (Delivery delivery, Approval approval) = await PendingAsync(bot);
        DeliveryLine cement = Assert.Single(delivery.Lines);
        RequestItem sand = request.Items.Single(static item => item.Name.StartsWith("Пісок", StringComparison.Ordinal));

        await bot.TapAsAsync(ApprovalCallbacks.Correct(approval.Id), MaterialsHarness.OfficeAccount);
        await bot.SendFormAsAsync(MaterialsHarness.OfficeAccount, DeliveryCorrectionFlow.FormId, new Dictionary<string, object>
        {
            ["d"] = Id(delivery.Id),
            ["l1"] = Id(cement.Id),
            ["r1"] = Id(cement.RequestItemId!.Value),
            ["s1"] = false,
            ["q1"] = "18",
            ["p1"] = "5,50",
            ["nn1"] = "Пісок річковий митий",
            ["nq1"] = "3",
            ["nu1"] = string.Empty,
            ["np1"] = "350",
            ["nr1"] = Id(sand.Id),
            ["ns1"] = false,
            ["nn2"] = string.Empty,
            ["nq2"] = string.Empty,
            ["nu2"] = string.Empty,
            ["np2"] = string.Empty,
            ["nr2"] = string.Empty,
            ["ns2"] = false,
            ["c"] = "18 мішків, 2 пошкоджені",
        });

        string review = bot.MessagesTo(MaterialsHarness.OfficeAccount)[^1];
        Assert.Contains("✏️ Цемент М500", review, StringComparison.Ordinal);
        Assert.Contains("➕ Пісок річковий митий", review, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.correction.total", Formats.Money((18 * 5_50) + (3 * 350_00), "uk")), review, StringComparison.Ordinal);
        Assert.Contains(bot.Text("materials.correction.comment", "18 мішків, 2 пошкоджені"), review, StringComparison.Ordinal);

        int before = bot.Messages.Count;
        await bot.SendAsAsync(bot.Text("materials.correction.confirm"), MaterialsHarness.OfficeAccount);

        Assert.Equal(ApprovalStatuses.Corrected, (await bot.Approvals.FindAsync(approval.Id))!.Status);
        Assert.Equal(18m, await bot.DeliveredAsync(cement.RequestItemId!.Value));
        Assert.Equal(3m, await bot.DeliveredAsync(sand.Id));
        Delivery after = (await bot.DeliveryStore.FindAsync(delivery.Id, CancellationToken.None))!;
        Assert.Equal(DeliveryStatuses.Posted, after.Status);
        DeliveryLine changed = after.Lines.Single(line => line.Id == cement.Id);
        Assert.Equal((18m, (long?)5_50, (long?)99_00), (changed.Qty, changed.PriceKop, changed.SumKop));
        Assert.Equal(2m, changed.ShortageQty);
        DeliveryLine typed = after.Lines.Single(line => line.Id != cement.Id);
        Assert.Equal(("Пісок річковий митий", "т", 2), (typed.NameInDoc, typed.Unit, typed.LineNo));
        Assert.Equal((DeliveryLineStatuses.Posted, MatchKinds.Manual, (long?)1_050_00), (typed.Status, typed.MatchKind, typed.SumKop));
        Assert.Null(typed.DocumentId);
        Assert.Equal("18 мішків, 2 пошкоджені", (await bot.Approvals.FindAsync(approval.Id))!.Comment);

        // The foreman hears it once, from the posting, with the estimator's words in it — not a second message from
        // the approval saying who corrected it.
        bot.Clock.Advance(TimeSpan.FromMinutes(2));
        await bot.DrainAsync();
        List<string> told = [.. bot.Messages.Skip(before)];
        string posting = Assert.Single(told, message => message.Contains("18 мішків, 2 пошкоджені", StringComparison.Ordinal));
        Assert.Contains("✔️ Накладну РН-2 проведено.", posting, StringComparison.Ordinal);
        Assert.Contains(bot.Text("notify.comment", "18 мішків, 2 пошкоджені"), posting, StringComparison.Ordinal);
        Assert.DoesNotContain(told, message => message.Contains(bot.Office.FullName, StringComparison.Ordinal));
    }

    [DatabaseFact]
    public async Task ALineNotToBeCountedIsStruckOffAndNothingCountedIsARejectionAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ALineNotToBeCountedIsStruckOffAndNothingCountedIsARejectionAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100), ("2", "Пісок річковий", "т", 50));
        Request request = await bot.OrderedAsync("1 20. 2 5");
        bot.Reader.Reads("РН-3", null, "Будпостач", 1_150_00,
            ("Цемент М500", "мішок", 20, 5_00, 100_00),
            ("Пісок річковий", "т", 3, 350_00, 1_050_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);
        (Delivery delivery, Approval approval) = await PendingAsync(bot);
        DeliveryLine first = delivery.Lines[0];
        DeliveryLine second = delivery.Lines[1];

        await bot.TapAsAsync(ApprovalCallbacks.Correct(approval.Id), MaterialsHarness.OfficeAccount);
        await bot.SendFormAsAsync(MaterialsHarness.OfficeAccount, DeliveryCorrectionFlow.FormId, Form(delivery, (first, Id(first.RequestItemId!.Value)), (second, DeliveryCorrectionFlow.Excluded)));
        Assert.Contains(bot.Text("materials.correction.line.excluded", second.NameInDoc, "3 т × " + Formats.Money(350_00, "uk")), bot.MessagesTo(MaterialsHarness.OfficeAccount)[^1], StringComparison.Ordinal);
        await bot.SendAsAsync(bot.Text("materials.correction.confirm"), MaterialsHarness.OfficeAccount);

        Delivery after = (await bot.DeliveryStore.FindAsync(delivery.Id, CancellationToken.None))!;
        Assert.Equal(DeliveryStatuses.Posted, after.Status);
        Assert.Equal(DeliveryLineStatuses.Rejected, after.Lines.Single(line => line.Id == second.Id).Status);
        Assert.Equal(0m, await bot.DeliveredAsync(second.RequestItemId!.Value));

        // Nothing counted at all is a refusal of the document, with the estimator's words as the reason.
        bot.Reader.Reads("РН-4", null, "Будпостач", 1_050_00, ("Пісок річковий", "т", 3, 350_00, 1_050_00));
        await bot.DeliverNoteAsync("page-2", request.PublicId);
        (Delivery other, Approval otherApproval) = await PendingAsync(bot);
        await bot.TapAsAsync(ApprovalCallbacks.Correct(otherApproval.Id), MaterialsHarness.OfficeAccount);
        await bot.SendFormAsAsync(MaterialsHarness.OfficeAccount, DeliveryCorrectionFlow.FormId, Form(other, "не наша поставка", (other.Lines[0], DeliveryCorrectionFlow.Excluded)));
        await bot.SendAsAsync(bot.Text("materials.correction.confirm"), MaterialsHarness.OfficeAccount);

        Assert.Equal(ApprovalStatuses.Rejected, (await bot.Approvals.FindAsync(otherApproval.Id))!.Status);
        Delivery rejected = (await bot.DeliveryStore.FindAsync(other.Id, CancellationToken.None))!;
        Assert.Equal((DeliveryStatuses.Rejected, "не наша поставка"), (rejected.Status, rejected.RejectReason));
        Assert.Contains(bot.MessagesTo(MaterialsHarness.OfficeAccount), message => message.Contains(bot.Text("materials.correction.done.rejected", other.PublicId), StringComparison.Ordinal));
    }

    /// <summary>
    /// The form is somebody's webview, and every value is a claim (SECURITY §5): a request line of another object, a
    /// quantity that is not one, a document that is not this one — each is answered where it is read, and nothing is
    /// written; a verdict naming a line of another document changes nothing either.
    /// </summary>
    [DatabaseFact]
    public async Task WhatTheFormClaimsIsCheckedWhereItIsReadAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(WhatTheFormClaimsIsCheckedWhereItIsReadAsync), sites: 2);
        Request elsewhere = await bot.OrderedAsync("пісок 3 т", bot.Sites[1].Name);
        Request request = await bot.OrderedAsync("цемент 20 мішок", bot.Site.Name);
        bot.Reader.Reads("РН-5", null, "Будпостач", 100_00, ("Цемент", "мішок", 20, 5_00, 100_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId, bot.Site.Name);
        (Delivery delivery, Approval approval) = await PendingAsync(bot);
        DeliveryLine line = Assert.Single(delivery.Lines);
        await bot.TapAsAsync(ApprovalCallbacks.Correct(approval.Id), MaterialsHarness.OfficeAccount);

        // Another document's form.
        await bot.SendFormAsAsync(MaterialsHarness.OfficeAccount, DeliveryCorrectionFlow.FormId, new Dictionary<string, object> { ["d"] = "999999", ["l1"] = Id(line.Id) });
        Assert.Contains(bot.Text("materials.correction.unreadable"), bot.MessagesTo(MaterialsHarness.OfficeAccount)[^1], StringComparison.Ordinal);

        // A request line of the other object, and a quantity of nothing.
        await bot.SendFormAsAsync(MaterialsHarness.OfficeAccount, DeliveryCorrectionFlow.FormId, Form(delivery, (line, Id(elsewhere.Items[0].Id))));
        Assert.Contains(bot.Text("materials.correction.err.choice", "1", line.NameInDoc), bot.MessagesTo(MaterialsHarness.OfficeAccount)[^1], StringComparison.Ordinal);
        Dictionary<string, object> zero = Form(delivery, (line, Id(request.Items[0].Id)));
        zero["q1"] = "0";
        await bot.SendFormAsAsync(MaterialsHarness.OfficeAccount, DeliveryCorrectionFlow.FormId, zero);
        Assert.Contains(bot.Text("materials.correction.err.qty", "1", line.NameInDoc), bot.MessagesTo(MaterialsHarness.OfficeAccount)[^1], StringComparison.Ordinal);
        Assert.True((await bot.Approvals.FindAsync(approval.Id))!.IsOpen);

        // A verdict straight to Core naming another object's line is not this document's to change.
        bot.Reader.Reads("РН-6", null, "Будпостач", 1_050_00, ("Пісок", "т", 3, 350_00, 1_050_00));
        await bot.DeliverNoteAsync("page-2", elsewhere.PublicId, bot.Sites[1].Name);
        Delivery foreign = (await bot.Deliveries.OfDayAsync(bot.Foreman.Id, bot.Today, CancellationToken.None)).Single(candidate => candidate.DocNo == "РН-6");
        Result<Approval> decided = await bot.Approvals.DecideAsync(
            approval.Id,
            new ApprovalDecision(
                ItemVerdicts.Approve,
                Items:
                [
                    new ItemVerdict(line.Id, ItemVerdicts.Approve),
                    new ItemVerdict(foreign.Lines[0].Id, ItemVerdicts.Reject, "чуже"),
                ]),
            bot.Office.Id);
        Assert.True(decided.IsSuccess, decided.Error?.ToString());
        Assert.NotEqual(DeliveryLineStatuses.Rejected, (await bot.DeliveryStore.FindAsync(foreign.Id, CancellationToken.None))!.Lines[0].Status);
    }

    /// <summary>The model could not be reached: the document reaches the estimator with no lines, and the form is where they go in.</summary>
    [DatabaseFact]
    public async Task WhenTheModelCouldNotReadItTheEstimatorTypesTheLinesInAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(WhenTheModelCouldNotReadItTheEstimatorTypesTheLinesInAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100));
        Request request = await bot.OrderedAsync("1 20");
        bot.Reader.Unavailable("AI is switched off by configuration", AiErrors.Disabled);
        await bot.DeliverNoteAsync("page-1", request.PublicId);
        (Delivery delivery, Approval approval) = await PendingAsync(bot);
        Assert.Empty(delivery.Lines);

        await bot.TapAsAsync(ApprovalCallbacks.Correct(approval.Id), MaterialsHarness.OfficeAccount);
        Assert.Contains(bot.Text("materials.review.no_lines"), bot.MessagesTo(MaterialsHarness.OfficeAccount)[^1], StringComparison.Ordinal);
        await bot.SendFormAsAsync(MaterialsHarness.OfficeAccount, DeliveryCorrectionFlow.FormId, new Dictionary<string, object>
        {
            ["d"] = Id(delivery.Id),
            ["nn1"] = "Цемент ПЦ-500",
            ["nq1"] = "20",
            ["nu1"] = "мішок",
            ["np1"] = "152,50",
            ["nr1"] = Id(request.Items[0].Id),
            ["ns1"] = false,
        });
        await bot.SendAsAsync(bot.Text("materials.correction.confirm"), MaterialsHarness.OfficeAccount);

        Assert.Equal(20m, await bot.DeliveredAsync(request.Items[0].Id));
        DeliveryLine typed = Assert.Single((await bot.DeliveryStore.FindAsync(delivery.Id, CancellationToken.None))!.Lines);
        Assert.Equal(("Цемент ПЦ-500", (long?)152_50, (long?)3_050_00, DeliveryLineStatuses.Posted), (typed.NameInDoc, typed.PriceKop, typed.SumKop, typed.Status));
    }

    /// <summary>A by-words delivery has no price; the form's price is the price, so ✅ is no longer refused.</summary>
    [DatabaseFact]
    public async Task APriceTypedOnTheFormIsWhatTheByWordsDeliveryWasMissingAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(APriceTypedOnTheFormIsWhatTheByWordsDeliveryWasMissingAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100));
        Request request = await bot.OrderedAsync("1 20");
        await bot.InvoiceAsync();
        await bot.SendAsync(bot.Text("materials.invoice.request.words"));
        await bot.SendAsync(bot.Buttons.First(static caption => caption.Contains("Цемент", StringComparison.Ordinal)));
        await bot.SendAsync("12");
        await bot.SendAsync(bot.Text("confirm.yes"));
        (Delivery delivery, Approval approval) = await PendingAsync(bot);
        DeliveryLine line = Assert.Single(delivery.Lines);

        await bot.TapAsAsync(ApprovalCallbacks.Correct(approval.Id), MaterialsHarness.OfficeAccount);
        Dictionary<string, object> form = Form(delivery, (line, Id(request.Items[0].Id)));
        form["p1"] = "152,50";
        await bot.SendFormAsAsync(MaterialsHarness.OfficeAccount, DeliveryCorrectionFlow.FormId, form);
        await bot.SendAsAsync(bot.Text("materials.correction.confirm"), MaterialsHarness.OfficeAccount);

        Assert.Equal(12m, await bot.DeliveredAsync(request.Items[0].Id));
        Assert.Equal((long?)152_50, (await bot.DeliveryStore.FindAsync(delivery.Id, CancellationToken.None))!.Lines[0].PriceKop);
    }

    /// <summary>
    /// The page: every line with its choices and values, the empty rows, the document's id carried back — and, while the
    /// estimator is still looking at the result in the chat, what the form sent last time. The chat's button opens it.
    /// </summary>
    [DatabaseFact]
    public async Task TheFormPageShowsEveryLineAndWhatWasSentLastTimeAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(TheFormPageShowsEveryLineAndWhatWasSentLastTimeAsync));
        bot.Platform.Services.GetRequiredService<IOptionsMonitor<MiniAppOptions>>().CurrentValue.BaseUrl = "https://bot.test";
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100));
        Request request = await bot.OrderedAsync("1 20");
        bot.Reader.Reads("РН-7", null, "Будпостач", 100_00, ("Цемент М500", "мішок", 20, 5_00, 100_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);
        (Delivery delivery, Approval approval) = await PendingAsync(bot);
        DeliveryLine line = Assert.Single(delivery.Lines);
        IMiniAppPageProvider page = bot.Platform.Services.GetServices<IMiniAppPageProvider>().Single(static candidate => candidate.Route == DeliveryCorrectionFlow.Route);
        Assert.Equal([RoleCodes.Office, RoleCodes.Admin], page.AllowedRoles);

        // The chat's bottom-keyboard button opens this very page for this very document.
        await bot.TapAsAsync(ApprovalCallbacks.Correct(approval.Id), MaterialsHarness.OfficeAccount);
        string? opened = bot.Telegram.Sent
            .LastOrDefault(static message => message.ChatId == MaterialsHarness.OfficeAccount && message.Message.ReplyKeyboard is not null)
            ?.Message.ReplyKeyboard!.WebApps.GetValueOrDefault(bot.Text("materials.correction.open"));
        Assert.StartsWith("https://bot.test/app/materials/delivery?d=" + Id(delivery.Id) + "&ticket=", opened, StringComparison.Ordinal);

        MiniAppForm form = (await RenderAsync(bot, page, delivery.Id)).Form!;
        Assert.Equal(DeliveryCorrectionFlow.FormId, form.Id);
        Assert.Equal(Id(delivery.Id), Field(form, "d").Value);
        Assert.Equal(Id(line.Id), Field(form, "l1").Value);
        MiniAppField choice = Field(form, "r1");
        Assert.Equal(Id(line.RequestItemId!.Value), choice.Value);
        Assert.Contains(choice.Options, static option => option.Value == DeliveryCorrectionFlow.Excluded);
        Assert.DoesNotContain(choice.Options, static option => option.Value.Length == 0); // bound already: nothing to «оберіть»
        Assert.Equal(("20", "5,00"), (Field(form, "q1").Value, Field(form, "p1").Value));
        Assert.Equal(MiniAppFieldKind.Number, Field(form, "q1").Kind);
        Assert.Contains(form.Fields, static field => field.Key == "nn2"); // two empty rows under a read document
        Assert.DoesNotContain(form.Fields, static field => field.Key == "nn3");

        // After an answer, the page opens with it.
        Dictionary<string, object> answer = Form(delivery, (line, Id(line.RequestItemId!.Value)));
        answer["q1"] = "18";
        await bot.SendFormAsAsync(MaterialsHarness.OfficeAccount, DeliveryCorrectionFlow.FormId, answer);
        Assert.Equal("18", Field((await RenderAsync(bot, page, delivery.Id)).Form!, "q1").Value);

        // A decided document is a page that says so.
        await bot.SendAsAsync(bot.Text("materials.correction.confirm"), MaterialsHarness.OfficeAccount);
        MiniAppPage gone = await RenderAsync(bot, page, delivery.Id);
        Assert.Null(gone.Form);
        Assert.Equal(bot.Text("materials.app.delivery.gone"), gone.Empty);
    }

    /// <summary>Two estimators at once: the second one's ✅ in the correction finds it decided and says by whom.</summary>
    [DatabaseFact]
    public async Task ACorrectionOfADocumentDecidedMeanwhileSaysWhoDecidedItAsync()
    {
        await using MaterialsHarness bot = await MaterialsHarness.StartAsync(nameof(ACorrectionOfADocumentDecidedMeanwhileSaysWhoDecidedItAsync));
        await bot.SheetAsync(bot.Site, ("1", "Цемент М500", "мішок", 100));
        Request request = await bot.OrderedAsync("1 20");
        bot.Reader.Reads("РН-8", null, "Будпостач", 100_00, ("Цемент М500", "мішок", 20, 5_00, 100_00));
        await bot.DeliverNoteAsync("page-1", request.PublicId);
        (Delivery delivery, Approval approval) = await PendingAsync(bot);

        await bot.TapAsAsync(ApprovalCallbacks.Correct(approval.Id), MaterialsHarness.OfficeAccount);
        await bot.SendFormAsAsync(MaterialsHarness.OfficeAccount, DeliveryCorrectionFlow.FormId, Form(delivery, (delivery.Lines[0], Id(delivery.Lines[0].RequestItemId!.Value))));
        Assert.True((await bot.Approvals.DecideAsync(approval.Id, new ApprovalDecision(ItemVerdicts.Approve), bot.Office.Id)).IsSuccess);

        await bot.SendAsAsync(bot.Text("materials.correction.confirm"), MaterialsHarness.OfficeAccount);
        Assert.Contains(bot.Text("approval.already_decided", bot.Office.FullName), bot.MessagesTo(MaterialsHarness.OfficeAccount)[^2] + bot.MessagesTo(MaterialsHarness.OfficeAccount)[^1], StringComparison.Ordinal);
        Assert.Equal(20m, await bot.DeliveredAsync(request.Items[0].Id));
    }

    private static string Id(long id) => id.ToString(CultureInfo.InvariantCulture);

    private static async Task<(Delivery Delivery, Approval Approval)> PendingAsync(MaterialsHarness bot)
    {
        Approval approval = (await bot.Approvals.PendingForRoleAsync(RoleCodes.Office))[^1];
        Delivery delivery = (await bot.DeliveryStore.FindAsync(approval.SubjectId, CancellationToken.None))!;
        return (delivery, approval);
    }

    /// <summary>What the page sends for <paramref name="lines"/>, each as it is but for its choice.</summary>
    private static Dictionary<string, object> Form(Delivery delivery, params (DeliveryLine Line, string Choice)[] lines) =>
        Form(delivery, string.Empty, lines);

    private static Dictionary<string, object> Form(Delivery delivery, string comment, params (DeliveryLine Line, string Choice)[] lines)
    {
        Dictionary<string, object> values = new(StringComparer.Ordinal) { ["d"] = Id(delivery.Id), ["c"] = comment };
        int index = 0;
        foreach ((DeliveryLine line, string choice) in lines)
        {
            index++;
            string at = index.ToString(CultureInfo.InvariantCulture);
            values["l" + at] = Id(line.Id);
            values["r" + at] = choice;
            values["s" + at] = line.IsSubstitution;
            values["q" + at] = line.Qty.ToString(CultureInfo.InvariantCulture);
            values["p" + at] = line.PriceKop is { } price ? (price / 100m).ToString("0.00", CultureInfo.InvariantCulture) : string.Empty;
        }

        return values;
    }

    private static Task<MiniAppPage> RenderAsync(MaterialsHarness bot, IMiniAppPageProvider page, long deliveryId) =>
        page.RenderAsync(
            new MiniAppContext(bot.Office, "uk", new MiniAppQuery(new Dictionary<string, string>(StringComparer.Ordinal) { ["d"] = Id(deliveryId) }))
            {
                Bot = MaterialsHarness.Bot,
            },
            CancellationToken.None);

    private static MiniAppField Field(MiniAppForm form, string key) => Assert.Single(form.Fields, field => field.Key == key);
}
