using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.MiniApp;
using IBK.Bots.Core.Abstractions.Telegram;
using IBK.Bots.Core.Ui;

namespace IBK.Bots.Admin.Infrastructure.Flows;

/// <summary>
/// ⚙️ Налаштування (plan/18 §4, revised 2026-10-06). Every policy in the catalogue and its effective value are the
/// Mini App's list — «📋 Усі налаштування», the section's one button; a row opens the key's form with the one control
/// its type calls for (a switch, a number, a time, a text), and what comes back is shown beside the current value
/// before it is written. A key's card, with «✏️ Змінити», is where ✅ lands afterwards.
/// <para>
/// Every key carries a description in all three languages (<c>setting.&lt;key&gt;.description</c> in Core's own
/// texts, beside the catalogue that declares the key), and <c>TextKeysTests</c> refuses a key without one. The card
/// still copes with a missing description by saying so — part 18 shipped believing the edited keys had one, and not
/// one of the fifty-four did, which part 21's review found by reading rather than by any test failing.
/// </para>
/// </summary>
internal static class SettingSteps
{
    internal const string KeyKey = "st_key";

    /// <summary>What the form sent back for the selected key, shown before it is written.</summary>
    internal const string NewValueKey = "st_new";

    /// <summary>The form's id and field key, shared with <see cref="MiniApp.SettingFormPage"/>.</summary>
    internal const string FormId = "setting";
    internal const string KeyField = "key";
    internal const string ValueField = "value";

    private const string AllAction = "all";
    private const string EditAction = "edit";
    private const string SaveAction = "save";
    private const string CancelAction = "cancel";

    public static IEnumerable<IStep> All(AdminService service, ISettings settings, IMiniAppLinks links) =>
    [
        new SectionStep(settings, links),
        new CardStep(settings, links),
        new EditStep(service, settings, links),
    ];

    /// <summary>
    /// ⚙️ Налаштування, the section (owner 2026-10-06): one button, «📋 Усі налаштування», which is the Mini App's
    /// list; a row opens the key's form, and the form answers here — the key it names is selected, the value shown
    /// beside the current one. No key is a button in the chat any more.
    /// </summary>
    private sealed record SectionStep(ISettings Settings, IMiniAppLinks Links)
        : UiStep(AdminSteps.Settings, "admin.settings.title", AdminSteps.SettingEdit)
    {
        public override StepInput Accepts => StepInput.Buttons | StepInput.WebAppData;

        public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            ScreenOption? all = Links.KeyboardButton(AllAction, context.Text("admin.settings.all"), AdminRoutes.Settings);
            return Task.FromResult(new Screen(
                Where(context, ModuleCodes.Admin, "admin.settings.title"),
                context.Text("admin.settings.what", Settings.All().Count.ToString(CultureInfo.InvariantCulture)),
                context.Text("admin.settings.next"))
            {
                Details = all is null ? [context.Text("admin.form.no_app")] : [],
                Keyboard = all is null ? ScreenKeyboard.Pairs([]) : new ScreenKeyboard([[all]]),
            });
        }

        public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(input);

            if (input.WebAppData is not { } sent)
            {
                return Task.FromResult(StepResult.Stay(context.Text("admin.settings.hint")));
            }

            if (MiniAppFormAnswer.Parse(sent.Data) is not { } answer
                || answer.Form != FormId
                || answer.Text(KeyField) is not { } key
                || Settings.Describe(key) is not { } setting)
            {
                return Task.FromResult(StepResult.Stay(context.Text("admin.form.unreadable")));
            }

            context.Draft.Set(KeyKey, setting.Key);
            context.Draft.Remove(NewValueKey);
            return Task.FromResult(Read(context, sent, setting) is { } hint ? StepResult.Stay(hint) : Advance());
        }
    }

    /// <summary>One key: what it is, what it is set to, and «✏️ Редагувати» on the keyboard, which opens the form.</summary>
    private sealed record CardStep(ISettings Settings, IMiniAppLinks Links)
        : UiStep(AdminSteps.SettingCard, "admin.settings.title", AdminSteps.Settings)
    {
        public override StepInput Accepts => StepInput.Buttons | StepInput.WebAppData;

        public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            if (Selected(context, Settings) is not { } setting)
            {
                return Task.FromResult(new Screen(context.Text("admin.settings.title"), context.Text("admin.settings.gone")));
            }

            string description = context.Text(setting.DescriptionKey);
            List<string> details =
            [
                context.Text("admin.settings.card.value", setting.GlobalValue ?? context.Text("admin.none")),
                context.Text("admin.settings.card.type", setting.ValueType),
            ];

            // A key nobody has written a description for says so, rather than showing its own resource key.
            details.Add(description == setting.DescriptionKey
                ? context.Text("admin.settings.card.no_description")
                : description);

            if (setting.Overrides.Count > 0)
            {
                details.Add(context.Text("admin.settings.card.overrides", setting.Overrides.Count.ToString(CultureInfo.InvariantCulture)));
            }

            ScreenOption? edit = Links.KeyboardButton(EditAction, context.Text("admin.settings.edit"), AdminRoutes.SettingForm + "?key=" + Uri.EscapeDataString(setting.Key));
            if (edit is null)
            {
                details.Add(context.Text("admin.form.no_app"));
            }

            return Task.FromResult(new Screen(
                Where(context, ModuleCodes.Admin, "admin.settings.title"),
                setting.Key,
                context.Text("admin.settings.card.next"))
            {
                Details = details,
                Monospace = true,
                Keyboard = edit is null ? ScreenKeyboard.Pairs([]) : new ScreenKeyboard([[edit]]),
            });
        }

        public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(input);

            if (Selected(context, Settings) is not { } setting)
            {
                return Task.FromResult(StepResult.Next(AdminSteps.Settings));
            }

            if (input.WebAppData is { } sent)
            {
                return Task.FromResult(Read(context, sent, setting) is { } hint ? StepResult.Stay(hint) : StepResult.Next(AdminSteps.SettingEdit));
            }

            return Task.FromResult(StepResult.Stay(context.Text("admin.settings.card.hint")));
        }
    }

    /// <summary>The value the form sent, beside the current one, with «✅ Зберегти» under it; the type refuses in its own words.</summary>
    private sealed record EditStep(AdminService Service, ISettings Settings, IMiniAppLinks Links)
        : UiStep(AdminSteps.SettingEdit, "admin.settings.title", AdminSteps.SettingCard)
    {
        public override StepInput Accepts => StepInput.Buttons | StepInput.WebAppData;

        public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);

            if (Selected(context, Settings) is not { } setting)
            {
                return Task.FromResult(new Screen(context.Text("admin.settings.title"), context.Text("admin.settings.gone")));
            }

            ScreenOption? edit = Links.KeyboardButton(EditAction, context.Text("admin.settings.edit"), AdminRoutes.SettingForm + "?key=" + Uri.EscapeDataString(setting.Key));
            return Task.FromResult(new Screen(
                Where(context, ModuleCodes.Admin, "admin.settings.title"),
                context.Text("admin.settings.edit.what", setting.Key),
                context.Text("admin.settings.edit.next"))
            {
                Details =
                [
                    context.Text("admin.settings.card.value", setting.GlobalValue ?? context.Text("admin.none")),
                    context.Text("admin.settings.edit.new", context.Draft.Get<string>(NewValueKey) ?? context.Text("admin.none")),
                ],
                Monospace = true,
                Inline =
                [
                    [InlineButtons.Step(context.Text("admin.people.edit.save"), SaveAction)],
                    [InlineButtons.Step(context.Text("admin.people.form.cancel"), CancelAction), InlineButtons.Menu(context)],
                ],
                Keyboard = edit is null ? ScreenKeyboard.Pairs([]) : new ScreenKeyboard([[edit]]),
            });
        }

        public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(input);

            if (Selected(context, Settings) is not { } setting)
            {
                return StepResult.Next(AdminSteps.Settings);
            }

            if (input.WebAppData is { } sent)
            {
                return Read(context, sent, setting) is { } hint ? StepResult.Stay(hint) : StepResult.Redraw();
            }

            switch (input.Button)
            {
                case SaveAction when context.Draft.Get<string>(NewValueKey) is { } value:
                    Result written = await Service.SetSettingAsync(setting.Key, value, context.User.Id, cancellationToken);
                    if (!written.IsSuccess)
                    {
                        return StepResult.Stay(Service.Explain(written.Error, context.Language));
                    }

                    context.Draft.Remove(NewValueKey);
                    return StepResult.Next(AdminSteps.SettingCard) with { Hint = context.Text("admin.settings.saved") };

                case CancelAction:
                    context.Draft.Remove(NewValueKey);
                    return StepResult.Next(AdminSteps.SettingCard) with { Hint = context.Text("admin.form.cancelled") };

                default:
                    return StepResult.Stay(context.Text("admin.settings.edit.hint"));
            }
        }
    }

    /// <summary>
    /// The form's answer for the selected key: the value, as text, checked by the key's own type — a switch comes
    /// back as a boolean and is written as «true»/«false». The hint when it is refused.
    /// </summary>
    private static string? Read(FlowContext context, IncomingWebAppData sent, SettingDescriptor setting)
    {
        if (MiniAppFormAnswer.Parse(sent.Data) is not { } answer || answer.Form != FormId || answer.Text(KeyField) != setting.Key)
        {
            return context.Text("admin.form.unreadable");
        }

        string value = setting.ValueType == SettingValueTypes.Bool
            ? (answer.Flag(ValueField) ? "true" : "false")
            : answer.Text(ValueField) ?? string.Empty;
        if (!SettingValueTypes.IsValid(setting.ValueType, value))
        {
            return context.Text("admin.settings.value.hint", setting.ValueType);
        }

        context.Draft.Set(NewValueKey, value);
        return null;
    }

    internal static SettingDescriptor? Selected(FlowContext context, ISettings settings) =>
        context.Draft.Get<string>(KeyKey) is { } key ? settings.Describe(key) : null;

    /// <summary>Keys by module and then alphabetically, so the same key is in the same place every time.</summary>
    internal static IReadOnlyList<SettingDescriptor> Ordered(ISettings settings) =>
        [.. settings.All()
            .OrderBy(static setting => setting.ModuleCode ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(static setting => setting.Key, StringComparer.Ordinal)];
}
