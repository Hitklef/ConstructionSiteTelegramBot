using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Modules;
using IBK.Bots.Core.Localization;
using IBK.Bots.Materials.Application.Abstractions;
using IBK.Bots.Materials.Domain;
using IBK.Bots.Materials.Infrastructure.Deliveries;
using IBK.Bots.Materials.Infrastructure.Flows;

namespace IBK.Bots.Materials.Infrastructure.MiniApp;

/// <summary>
/// The delivery correction form (plan/17 §10, 2026-10-07): every line of a document waiting for the estimator — the
/// request line it is counted against, or «не враховувати»; an analogue or not; how much; at what price — and empty
/// rows for the lines the model missed (all of them, when it could not be reached). It is filled from the document,
/// or from what the form sent last time while the estimator is still looking at it, and it writes nothing: its values
/// go into the chat, where <see cref="DeliveryCorrectionFlow"/> reads them as if typed. Opened only from that flow's
/// button, for a document still open to a decision; anything else is answered as a document that is gone.
/// </summary>
internal sealed class DeliveryFormPage(DeliveryService deliveries, IDraftAdministration drafts, ITexts texts) : IMiniAppPageProvider
{
    public string Route => DeliveryCorrectionFlow.Route;

    public string ModuleCode => ModuleCodes.Materials;

    public string TitleKey => "materials.app.delivery.title";

    public IReadOnlyList<string> AllowedRoles => [RoleCodes.Office, RoleCodes.Admin];

    /// <summary>Reached from the chat's button only: without a conversation to answer into, the form has nowhere to go.</summary>
    public bool OnHome => false;

    public async Task<MiniAppPage> RenderAsync(MiniAppContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        string language = context.Language;
        Delivery? delivery = context.Query.Number(DeliveryCorrectionFlow.DeliveryField) is { } id
            ? await deliveries.FindAsync(id, cancellationToken)
            : null;
        if (delivery is not { Status: DeliveryStatuses.AwaitingOffice })
        {
            return new MiniAppPage(texts.Resolve(TitleKey, language))
            {
                Empty = texts.Resolve("materials.app.delivery.gone", language),
                Links = [MiniAppLink.Close(texts.Resolve("app.back.chat", language))],
            };
        }

        // What the form sent last time, when this person's conversation is the correction of this very document.
        FlowDraft? draft = await DraftAsync(context, delivery, cancellationToken);
        Dictionary<long, LineCorrection> corrections = draft is null ? [] : DeliveryCorrectionFlow.Corrections(draft);
        List<AddedLine> added = draft is null ? [] : DeliveryCorrectionFlow.Added(draft);
        IReadOnlyList<DeliveryLineOption> options = await deliveries.LineOptionsAsync(delivery, cancellationToken);
        IReadOnlyList<DeliveryLine> live = DeliveryCorrectionFlow.Live(delivery);
        IReadOnlyList<DeliveryLine> shown = DeliveryCorrectionFlow.OnForm(delivery, corrections);
        Dictionary<long, DeliveryDocument> papers = delivery.Documents.ToDictionary(static paper => paper.Id);

        List<MiniAppField> fields =
        [
            new(DeliveryCorrectionFlow.DeliveryField, string.Empty, MiniAppFieldKind.Hidden) { Value = delivery.Id.ToString(CultureInfo.InvariantCulture) },
        ];

        int index = 0;
        foreach (DeliveryLine line in shown)
        {
            index++;
            corrections.TryGetValue(line.Id, out LineCorrection? correction);
            string? choice = correction?.Choice ?? line.RequestItemId?.ToString(CultureInfo.InvariantCulture);
            fields.Add(new MiniAppField("h" + index.ToString(CultureInfo.InvariantCulture), Heading(line, language), MiniAppFieldKind.Section)
            {
                Hint = About(line, papers, language),
            });
            fields.Add(new MiniAppField(DeliveryCorrectionFlow.LineField(index), string.Empty, MiniAppFieldKind.Hidden) { Value = line.Id.ToString(CultureInfo.InvariantCulture) });
            fields.Add(new MiniAppField(DeliveryCorrectionFlow.ChoiceField(index), texts.Resolve("materials.app.delivery.request", language), MiniAppFieldKind.Choice)
            {
                Value = choice ?? string.Empty,
                Options = [.. Choices(options, choice is null, excluded: true, language)],
                Required = true,
            });
            fields.Add(new MiniAppField(DeliveryCorrectionFlow.SubstitutionField(index), texts.Resolve("materials.app.delivery.substitution", language), MiniAppFieldKind.Toggle)
            {
                Value = (correction?.IsSubstitution ?? line.IsSubstitution) ? "1" : null,
            });
            fields.Add(new MiniAppField(DeliveryCorrectionFlow.QtyField(index), texts.Resolve("materials.app.delivery.qty", language, line.Unit ?? string.Empty), MiniAppFieldKind.Number)
            {
                Value = DeliveryCorrectionFlow.Amount(correction?.Qty ?? line.Qty),
                Required = true,
            });
            fields.Add(new MiniAppField(DeliveryCorrectionFlow.PriceField(index), texts.Resolve("materials.app.delivery.price", language), MiniAppFieldKind.Number)
            {
                Value = (correction?.PriceKop ?? line.PriceKop) is { } price ? DeliveryCorrectionFlow.Price(price) : null,
                Hint = texts.Resolve("materials.app.delivery.price.hint", language),
            });
        }

        int rows = added.Count + (live.Count == 0 ? DeliveryCorrectionFlow.SpareRowsWithoutLines : DeliveryCorrectionFlow.SpareRows);
        for (int row = 1; row <= rows; row++)
        {
            AddedLine? typed = row <= added.Count ? added[row - 1] : null;
            string number = row.ToString(CultureInfo.InvariantCulture);
            fields.Add(new MiniAppField("nh" + number, texts.Resolve("materials.app.delivery.added", language, number), MiniAppFieldKind.Section)
            {
                Hint = row == 1 ? texts.Resolve("materials.app.delivery.added.hint", language) : null,
            });
            fields.Add(new MiniAppField(DeliveryCorrectionFlow.NewNameField(row), texts.Resolve("materials.app.delivery.name", language), MiniAppFieldKind.Text) { Value = typed?.Name });
            fields.Add(new MiniAppField(DeliveryCorrectionFlow.NewChoiceField(row), texts.Resolve("materials.app.delivery.request", language), MiniAppFieldKind.Choice)
            {
                Value = typed?.RequestItemId.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                Options = [.. Choices(options, unchosen: true, excluded: false, language)],
            });
            fields.Add(new MiniAppField(DeliveryCorrectionFlow.NewQtyField(row), texts.Resolve("materials.app.delivery.qty.plain", language), MiniAppFieldKind.Number)
            {
                Value = typed is null ? null : DeliveryCorrectionFlow.Amount(typed.Qty),
            });
            fields.Add(new MiniAppField(DeliveryCorrectionFlow.NewUnitField(row), texts.Resolve("materials.app.delivery.unit", language), MiniAppFieldKind.Text)
            {
                Value = typed?.Unit,
                Hint = row == 1 ? texts.Resolve("materials.app.delivery.unit.hint", language) : null,
            });
            fields.Add(new MiniAppField(DeliveryCorrectionFlow.NewPriceField(row), texts.Resolve("materials.app.delivery.price", language), MiniAppFieldKind.Number)
            {
                Value = typed?.PriceKop is { } price ? DeliveryCorrectionFlow.Price(price) : null,
            });
            fields.Add(new MiniAppField(DeliveryCorrectionFlow.NewSubstitutionField(row), texts.Resolve("materials.app.delivery.substitution", language), MiniAppFieldKind.Toggle)
            {
                Value = typed?.IsSubstitution == true ? "1" : null,
            });
        }

        fields.Add(new MiniAppField("ch", texts.Resolve("materials.app.delivery.comment.title", language), MiniAppFieldKind.Section));
        fields.Add(new MiniAppField(DeliveryCorrectionFlow.CommentField, texts.Resolve("materials.app.delivery.comment", language), MiniAppFieldKind.Text)
        {
            Value = draft is null ? null : DeliveryCorrectionFlow.Comment(draft),
            Hint = texts.Resolve("materials.app.delivery.comment.hint", language),
        });

        List<string> notes = [texts.Resolve("materials.app.delivery.note", language)];
        if (live.Count > shown.Count)
        {
            notes.Insert(0, texts.Resolve("materials.app.delivery.more", language, (live.Count - shown.Count).ToString(CultureInfo.InvariantCulture)));
        }

        return new MiniAppPage(texts.Resolve(TitleKey, language))
        {
            Lead = texts.Resolve("materials.app.delivery.lead", language, delivery.PublicId, deliveries.ObjectName(delivery.ObjectId)),
            Form = new MiniAppForm(DeliveryCorrectionFlow.FormId, fields, texts.Resolve("materials.app.delivery.submit", language))
            {
                Required = texts.Resolve("materials.app.delivery.required", language),
            },
            Notes = notes,
        };
    }

    /// <summary>
    /// The correction draft of this person's own chat with the bot that signed the page — a private chat, whose id is
    /// the person's Telegram id — when it is about this document; anything else prefills nothing.
    /// </summary>
    private async Task<FlowDraft?> DraftAsync(MiniAppContext context, Delivery delivery, CancellationToken cancellationToken)
    {
        if (context.Bot.Length == 0
            || context.Person.TelegramUserId is not { } chatId
            || await drafts.FindAsync(context.Bot, chatId, cancellationToken) is not { FlowCode: DeliveryCorrectionFlow.FlowCode } snapshot)
        {
            return null;
        }

        Delivery? subject = await deliveries.CorrectionSubjectAsync(DeliveryCorrectionFlow.ApprovalId(snapshot.Draft), cancellationToken);
        return subject?.Id == delivery.Id ? snapshot.Draft : null;
    }

    /// <summary>«3. Цемент М500 — 20 мішок × 250,00 ₴»: the line as the paper has it.</summary>
    private string Heading(DeliveryLine line, string language)
    {
        string amount = RequestCards.Amount(line.Qty, language) + (line.Unit is { Length: > 0 } unit ? " " + unit : string.Empty);
        if (line.PriceKop is { } price)
        {
            amount += " × " + Formats.Money(price, language);
        }

        return texts.Resolve("materials.app.delivery.line", language, line.LineNo.ToString(CultureInfo.InvariantCulture), line.NameInDoc, amount);
    }

    /// <summary>Which paper it is on, and what the matcher made of it.</summary>
    private string? About(DeliveryLine line, Dictionary<long, DeliveryDocument> papers, string language)
    {
        List<string> about = [];
        if (line.DocumentId is { } paperId && papers.Count > 1 && papers.TryGetValue(paperId, out DeliveryDocument? paper))
        {
            about.Add(paper.DocNo is { Length: > 0 } number
                ? number
                : texts.Resolve("materials.delivery.paper", language, paper.No.ToString(CultureInfo.InvariantCulture)));
        }

        if (line.NeedsAnswer)
        {
            about.Add(texts.Resolve("materials.app.delivery.question", language));
        }
        else if (line.Note is { Length: > 0 } note)
        {
            about.Add(note);
        }

        return about.Count == 0 ? null : string.Join(" · ", about);
    }

    /// <summary>The request lines to choose from, with «— оберіть —» first when nothing is chosen and «🚫 Не враховувати» last.</summary>
    private IEnumerable<MiniAppOption> Choices(IReadOnlyList<DeliveryLineOption> options, bool unchosen, bool excluded, string language)
    {
        if (unchosen)
        {
            yield return new MiniAppOption(string.Empty, texts.Resolve("materials.app.delivery.choose", language));
        }

        foreach (DeliveryLineOption option in options)
        {
            yield return new MiniAppOption(
                option.RequestItemId.ToString(CultureInfo.InvariantCulture),
                texts.Resolve("materials.app.delivery.option", language, option.RequestPublicId, option.Name, RequestCards.Amount(option.Left, language), option.Unit));
        }

        if (excluded)
        {
            yield return new MiniAppOption(DeliveryCorrectionFlow.Excluded, texts.Resolve("materials.app.delivery.exclude", language));
        }
    }
}
