using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Localization;
using IBK.Bots.Core.Modules;

namespace IBK.Bots.Core.Ui;

/// <summary>
/// The steps every module would otherwise write again (UI_KIT §4/§6). They are ordinary <see cref="IStep"/>s: a
/// module puts them in its flow, tells them where to go next, and writes only the steps that are actually its own.
/// Each of them stores its answer in the draft under a name the module chooses, so two of the same kind in one flow
/// do not collide.
/// </summary>
/// <param name="Code">The step's code inside its flow.</param>
/// <param name="TitleKey">Resource key of the breadcrumb's last part.</param>
/// <param name="Next">The step that follows; <see langword="null"/> finishes the flow.</param>
public abstract record UiStep(string Code, string TitleKey, string? Next) : IStep
{
    string IStep.Code => Code;

    public virtual StepInput Accepts => StepInput.Buttons;

    public virtual Task<StepResult?> EnterAsync(FlowContext context, CancellationToken cancellationToken) =>
        Task.FromResult<StepResult?>(null);

    public abstract Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken);

    public abstract Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken);

    /// <summary>Go to the next step, or finish when this was the last one.</summary>
    protected StepResult Advance(FlowResult? result = null) =>
        Next is { } next ? StepResult.Next(next) : StepResult.Finish(result ?? new FlowResult(ProcessingStates.Done, string.Empty));

    /// <summary>The screen's first line; every step of every module builds it the same way.</summary>
    protected static string Where(FlowContext context, string moduleCode, string titleKey) =>
        $"📍 {Conversation.ScreenRenderer.ModuleEmoji(moduleCode)} {context.Text(ModuleCodes.NameKey(moduleCode))}"
        + (context.Site is { } site ? $" › {site.Name}" : string.Empty)
        + $" › {context.Text(titleKey)}";
}

/// <summary>
/// Which object is this about (UI_KIT §4 <c>ObjectPicker</c>). Three decisions, all of them about a foreman's thumb:
/// a person with one object never sees this step, the object they used last is the first button, and archived
/// objects are not offered — a finished site is history, not a choice. More objects than fit on one screen
/// (<c>objects.per_page</c>, ten at most) are reached with «▾ Ще…», which turns the pages and comes round again.
/// </summary>
/// <param name="Code">Step code.</param>
/// <param name="ModuleCode">The module, for the breadcrumb and for the last-object memory.</param>
/// <param name="Next">Where to go once an object is chosen.</param>
/// <param name="State">Where "the object you used last" is remembered.</param>
public sealed record ObjectStep(string Code, string ModuleCode, string? Next, IUserModuleState State)
    : UiStep(Code, "object.title", Next)
{
    /// <summary>The setting that says how many objects one page shows (plan/05 §4); <see cref="PageSize"/> is the ceiling.</summary>
    public const string PerPageSetting = "objects.per_page";

    /// <summary>The «▾ Ще…» button: the next page, or the first one again after the last.</summary>
    private const string MoreAction = "more";

    /// <summary>Where the picker keeps the ids it offered, so a tap is matched without asking the database again.</summary>
    private string OfferedKey => Code + ".offered";

    /// <summary>Where the picker keeps the page it is showing.</summary>
    private string PageKey => Code + ".page";

    /// <summary>
    /// A foreman assigned to one object is never asked which one (UI_KIT §4): the step fills it in and the flow moves
    /// on, so the shortest path through the bot is one tap shorter for most people.
    /// </summary>
    public override async Task<StepResult?> EnterAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        IReadOnlyList<ObjectInfo> available = Available(context);

        // The flow was opened on an object already — a reminder about one site, a card. Asking which one would be
        // asking a question whose answer is on the screen the person just came from. The mark is spent here, so ◀️
        // Назад to this step still offers the picker.
        if (context.Draft.Get<bool>(FlowDraft.PresetObjectKey))
        {
            context.Draft.Remove(FlowDraft.PresetObjectKey);
            if (context.Draft.ObjectId is { } preset && available.Any(item => item.Id == preset))
            {
                await State.SetLastObjectAsync(context.User.Id, ModuleCode, preset, cancellationToken);
                return Advance();
            }
        }

        if (available.Count != 1)
        {
            // Arriving here starts at the first page, whatever page the person left the picker on last time.
            context.Draft.Remove(PageKey);
            return null;
        }

        context.Draft.ObjectId = available[0].Id;
        await State.SetLastObjectAsync(context.User.Id, ModuleCode, available[0].Id, cancellationToken);
        return Advance();
    }

    public override async Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        IReadOnlyList<ObjectInfo> available = Available(context);
        if (available.Count == 0)
        {
            return new Screen(Where(context, ModuleCode, TitleKey), context.Text("object.none"))
            {
                Keyboard = new ScreenKeyboard([]),
            };
        }

        long? last = await State.GetLastObjectAsync(context.User.Id, ModuleCode, cancellationToken);
        List<ObjectInfo> ordered = [.. available.OrderBy(static item => item.Name, StringComparer.CurrentCulture)];
        if (last is { } lastId && ordered.FirstOrDefault(item => item.Id == lastId) is { } recent)
        {
            ordered.Remove(recent);
            ordered.Insert(0, recent);
        }

        int pageSize = PageSizeOf(context);
        int pages = Math.Max(1, (ordered.Count + pageSize - 1) / pageSize);
        int page = Math.Clamp(context.Draft.Get<int>(PageKey), 0, pages - 1);
        IReadOnlyList<ObjectInfo> shown = [.. ordered.Skip(page * pageSize).Take(pageSize)];
        context.Draft.SetList(OfferedKey, shown.Select(static item => item.Id));

        List<ScreenOption> options =
        [
            .. shown.Select((item, index) => ScreenOption.Literal(
                index.ToString(CultureInfo.InvariantCulture),
                page == 0 && index == 0 && item.Id == last ? context.Text("object.last", item.Name) : item.Name)),
        ];

        if (pages > 1)
        {
            options.Add(context.Option(
                MoreAction,
                "object.more",
                (page + 1).ToString(CultureInfo.InvariantCulture),
                pages.ToString(CultureInfo.InvariantCulture)));
        }

        return new Screen(Where(context, ModuleCode, TitleKey), context.Text("object.what"), context.Text("object.next"))
        {
            Keyboard = ScreenKeyboard.Pairs(options),
        };
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (input.Button == MoreAction)
        {
            int pageSize = PageSizeOf(context);
            int pages = Math.Max(1, (Available(context).Count + pageSize - 1) / pageSize);
            context.Draft.Set(PageKey, (context.Draft.Get<int>(PageKey) + 1) % pages);
            return StepResult.Redraw();
        }

        IReadOnlyList<long> offered = context.Draft.GetList<long>(OfferedKey);
        if (input.Button is not { } action
            || !int.TryParse(action, NumberStyles.None, CultureInfo.InvariantCulture, out int index)
            || index < 0
            || index >= offered.Count)
        {
            return StepResult.Stay(context.Text("object.hint"));
        }

        long objectId = offered[index];

        // Authorised here, at execution time, against the directory — never against what the button said (SECURITY §3).
        if (!Available(context).Any(item => item.Id == objectId))
        {
            return StepResult.Stay(context.Text("object.hint"));
        }

        context.Draft.ObjectId = objectId;
        context.Draft.Remove(OfferedKey);
        context.Draft.Remove(PageKey);
        await State.SetLastObjectAsync(context.User.Id, ModuleCode, objectId, cancellationToken);
        return Advance();
    }

    /// <summary>How many objects fit on one screen before the list needs a second page (UI_KIT §4): the most a setting may ask for.</summary>
    public const int PageSize = 10;

    /// <summary>The page size the setting asks for, held between two and the ceiling; nonsense means the ceiling.</summary>
    private static int PageSizeOf(FlowContext context)
    {
        int asked = context.Setting<int>(PerPageSetting);
        return asked > 0 ? Math.Clamp(asked, 2, PageSize) : PageSize;
    }

    /// <summary>
    /// The objects this person may work on right now: theirs — or every one, for «усі об'єкти» — active, and not
    /// switched off for this module.
    /// </summary>
    private IReadOnlyList<ObjectInfo> Available(FlowContext context) =>
        [.. (context.User.AllObjects
                ? context.Objects.Active()
                : context.User.ObjectIds.Select(context.Objects.FindById).Where(static item => item is { IsActive: true }).Select(static item => item!))
            .Where(item => IsAllowed(context, item))];

    /// <summary>
    /// Whether this module is switched on for this person on this object. A module with no <c>access.module.*</c>
    /// key is not gated at all — the office and the administrator are role-gated instead (plan/18 §4), and the
    /// alternative, which this used to do, was to answer their picker with the *expenses* policy: a foreman's
    /// switch deciding what an administrator may see. An administrator is offered every object whatever the
    /// object's switch says (owner, 2026-10-15): the switch narrows the foremen of a site, not who runs the site.
    /// </summary>
    private bool IsAllowed(FlowContext context, ObjectInfo item)
    {
        string key = MainMenuComposer.AccessSetting(ModuleCode);
        return context.User.IsAdmin || context.Settings.Describe(key) is null || context.Settings.Resolve<bool>(key, context.User.Id, item.Id);
    }
}

/// <summary>
/// Which day is this about (UI_KIT §4 <c>DatePicker</c>). Today and yesterday are buttons because those are the two
/// answers a foreman gives; anything else is typed as <c>дд.мм</c>. The refusals name the rule that was broken —
/// "не можна в майбутньому", "старіше за N днів" — because "невірна дата" tells a person nothing.
/// </summary>
/// <param name="Code">Step code.</param>
/// <param name="ModuleCode">The module, for the breadcrumb.</param>
/// <param name="Next">Where to go once a date is chosen.</param>
/// <param name="DraftKey">Where the chosen day is stored in the draft.</param>
/// <param name="BackdateSetting">The policy that limits how far back this module allows; empty = no limit.</param>
public sealed record DateStep(string Code, string ModuleCode, string? Next, string DraftKey, string BackdateSetting = "")
    : UiStep(Code, "date.title", Next)
{
    public override StepInput Accepts => StepInput.Text;

    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        DateOnly today = Formats.Today(context.Clock);
        return Task.FromResult(new Screen(
            Where(context, ModuleCode, TitleKey),
            context.Text("date.what"),
            context.Text("date.next"))
        {
            Keyboard = ScreenKeyboard.Pairs(
            [
                context.Option("today", "date.today", Formats.Day(today)),
                context.Option("yesterday", "date.yesterday", Formats.Day(today.AddDays(-1))),
            ]),
        });
    }

    public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        DateOnly today = Formats.Today(context.Clock);
        DateOnly? chosen = input.Button switch
        {
            "today" => today,
            "yesterday" => today.AddDays(-1),
            _ => Formats.TryParseDay(input.Text, today, out DateOnly typed) ? typed : null,
        };

        if (chosen is not { } day)
        {
            return Task.FromResult(StepResult.Stay(context.Text("date.format_error")));
        }

        if (day > today)
        {
            return Task.FromResult(StepResult.Stay(context.Text("date.future")));
        }

        if (BackdateSetting.Length > 0 && context.Setting<int>(BackdateSetting) is > 0 and int limit && day < today.AddDays(-limit))
        {
            return Task.FromResult(StepResult.Stay(context.Text("date.too_old", limit)));
        }

        context.Draft.Set(DraftKey, day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        return Task.FromResult(Advance());
    }
}

/// <summary>One choice out of a short list of named options — "текстом чи фото?" and everything shaped like it.</summary>
/// <param name="Code">Step code.</param>
/// <param name="ModuleCode">The module, for the breadcrumb.</param>
/// <param name="WhatKey">Resource key of the question.</param>
/// <param name="DraftKey">Where the chosen value is stored.</param>
/// <param name="Choices">The options: the value stored, and the resource key of its caption.</param>
/// <param name="Routes">Which step each value leads to; a value with no route falls back to <paramref name="Next"/>.</param>
/// <param name="Next">Where to go when the chosen value has no route of its own.</param>
public sealed record ChoiceStep(
    string Code,
    string ModuleCode,
    string WhatKey,
    string DraftKey,
    IReadOnlyList<(string Value, string CaptionKey)> Choices,
    IReadOnlyDictionary<string, string> Routes,
    string? Next = null)
    : UiStep(Code, WhatKey + ".title", Next)
{
    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        // The question may name the object it is asked about («Що робимо на «{0}»?»); a text that does not simply
        // ignores it. Until 2026-09-28 nothing was passed, and the materials menu asked about «{0}».
        return Task.FromResult(new Screen(
            Where(context, ModuleCode, TitleKey),
            context.Text(WhatKey, context.Site?.Name ?? string.Empty),
            context.Text(WhatKey + ".next"))
        {
            Keyboard = ScreenKeyboard.Pairs([.. Choices.Select(choice => context.Option(choice.Value, choice.CaptionKey))]),
        });
    }

    public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (input.Button is not { } value || !Choices.Any(choice => choice.Value == value))
        {
            return Task.FromResult(StepResult.Stay(context.Text(WhatKey + ".hint")));
        }

        context.Draft.Set(DraftKey, value);
        return Task.FromResult(Routes.TryGetValue(value, out string? route) ? StepResult.Next(route) : Advance());
    }
}

/// <summary>A photo, and its caption as a hint to whatever will read it (UI_KIT §4 <c>PhotoPrompt</c>).</summary>
/// <param name="Code">Step code.</param>
/// <param name="ModuleCode">The module, for the breadcrumb.</param>
/// <param name="WhatKey">Resource key of the prompt.</param>
/// <param name="DraftKey">Where the file id is stored; the caption goes to <c>&lt;key&gt;_caption</c>.</param>
/// <param name="Next">Where to go once a photo arrived.</param>
public sealed record PhotoStep(string Code, string ModuleCode, string WhatKey, string DraftKey, string? Next)
    : UiStep(Code, WhatKey + ".title", Next)
{
    public override StepInput Accepts => StepInput.Photo;

    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Task.FromResult(new Screen(
            Where(context, ModuleCode, TitleKey),
            context.Text(WhatKey),
            context.Text(WhatKey + ".next"))
        {
            Keyboard = new ScreenKeyboard([]),
        });
    }

    public override Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        if (input.Photos is not { Count: > 0 } photos)
        {
            return Task.FromResult(StepResult.Stay(context.Text(WhatKey + ".hint")));
        }

        // The draft holds the id, never the bytes: a photo is downloaded by the job that needs it (plan/08 §8).
        context.Draft.Set(DraftKey, photos[0].FileId);
        context.Draft.Set(DraftKey + "_caption", input.Text);
        return Task.FromResult(Advance());
    }
}

/// <summary>
/// The last screen before anything is written (UI_KIT §4 <c>ConfirmationCard</c>): what is being sent, where it goes,
/// what happens next, and ✅ / ✏️ / ❌. Whether it is shown at all is the admin's decision, not the module's — see
/// <see cref="Conversation.PolicyGate"/>; when it is off the flow finishes straight away and says so.
/// </summary>
/// <param name="Code">Step code.</param>
/// <param name="ModuleCode">The module, for the breadcrumb and the emoji.</param>
/// <param name="Summary">How the draft reads on the card: the lines between the question and the answer.</param>
/// <param name="Complete">What actually happens on ✅; returns what the person is told.</param>
/// <param name="EditStep">Where ✏️ goes back to.</param>
/// <param name="Policy">The gate that decides whether the card is shown at all; without one it always is.</param>
/// <param name="FlowCode">The flow whose <c>confirm.&lt;flow&gt;</c> setting <paramref name="Policy"/> reads.</param>
public sealed record ConfirmStep(
    string Code,
    string ModuleCode,
    Func<FlowContext, IReadOnlyList<string>> Summary,
    Func<FlowContext, CancellationToken, Task<FlowResult>> Complete,
    string? EditStep = null,
    Conversation.PolicyGate? Policy = null,
    string FlowCode = "")
    : UiStep(Code, "confirm.title", null)
{
    /// <summary>The three actions of a confirmation card; the engine routes them back into this step.</summary>
    public const string Yes = "ok";

    public const string Edit = "edit";

    public const string No = "no";

    /// <summary>
    /// The card is skipped before it is ever drawn, not after the person has looked at it: arriving here with the
    /// policy off finishes the flow straight away, with the sentence that says why nothing was asked. A flow built
    /// without a gate confirms always, which is the safe answer to "nobody said" (see <see cref="Conversation.PolicyGate"/>).
    /// </summary>
    public override async Task<StepResult?> EnterAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (Policy is null || FlowCode.Length == 0)
        {
            return null;
        }

        FlowResult? skipped = await Policy.SkipAsync(FlowCode, context, Complete, cancellationToken);
        return skipped is null ? null : StepResult.Finish(skipped);
    }

    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Task.FromResult(new Screen(
            Where(context, ModuleCode, TitleKey),
            context.Text("confirm.what"),
            context.Text("confirm.next"))
        {
            Details = Summary(context),
            Monospace = true,
            Keyboard = ScreenKeyboard.Pairs(
            [
                context.Option(Yes, "confirm.yes"),
                context.Option(Edit, "confirm.edit"),
                context.Option(No, "confirm.no"),
            ]),
        });
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        return input.Button switch
        {
            Yes => StepResult.Finish(await Complete(context, cancellationToken)),
            Edit when EditStep is { } step => StepResult.Next(step),
            Edit => StepResult.Back,
            No => StepResult.Finish(new FlowResult(ProcessingStates.Cancelled, context.Text("confirm.cancelled"))),
            _ => StepResult.Stay(context.Text("confirm.hint")),
        };
    }
}

/// <summary>
/// Tick several things from a list (UI_KIT §4). Part 19 built one of these inside the report wizard, bound to a
/// report's questions throughout; this is the same screen written as a step any flow can put in a list — which is
/// what the administrator's «which foremen work here» and «which objects is this module on» both are.
/// <para>
/// The list is produced per render rather than held, because what is offered depends on what is already in the
/// draft: an administrator who has just created an object expects to see it in the next picker without leaving the
/// conversation. Selection lives in the draft under <paramref name="DraftKey"/>, so a flow can preselect by writing
/// it before this step is entered — which is how «edit the current set» differs from «choose a new one» without a
/// second step.
/// </para>
/// </summary>
/// <param name="Code">Step code.</param>
/// <param name="ModuleCode">The module, for the breadcrumb.</param>
/// <param name="WhatKey">Resource key of the sentence above the list; <c>&lt;key&gt;.hint</c> answers a wrong press.</param>
/// <param name="DraftKey">Where the chosen ids are kept.</param>
/// <param name="Options">What may be chosen, in the order it is shown.</param>
/// <param name="Next">Where to go once ✅ Готово is pressed.</param>
/// <param name="Minimum">How few may be chosen; 0 lets the person finish with none.</param>
/// <param name="OnDone">
/// What to do with the chosen ids when the list is left — saving them, most often. It answers null when it worked
/// and a sentence when it did not, and that sentence keeps the person on the list rather than moving them past a
/// save that failed. It is a function rather than an overridable member because a step is a record: composing one
/// is how every other step in this file is varied.
/// </param>
/// <param name="Inline">
/// The ticks go under the message instead of on the bottom keyboard, with ◀️ Назад · 🏠 Меню beside them — for a list
/// opened from a card whose buttons are there too (2026-09-28): a bottom keyboard is hidden while the phone's own is
/// open, and the admin's cards now follow typing.
/// </param>
public sealed record MultiSelectStep(
    string Code,
    string ModuleCode,
    string WhatKey,
    string DraftKey,
    Func<FlowContext, IReadOnlyList<SelectOption>> Options,
    string? Next,
    int Minimum = 0,
    Func<FlowContext, CancellationToken, Task<string?>>? OnDone = null,
    bool Inline = false) : UiStep(Code, WhatKey, Next)
{
    /// <summary>How many rows fit before the list needs a page (UI_KIT §4); the same eight part 19 settled on.</summary>
    public const int PageSize = 8;

    private const string DoneAction = "ms_done";
    private const string AllAction = "ms_all";
    private const string NextPageAction = "ms_next";
    private const string BackPageAction = "ms_back";

    /// <summary>The tick of one row: <c>ms_&lt;id&gt;</c>, which an inline button can carry as it is.</summary>
    private const string ToggleAction = "ms_";

    private string PageKey => DraftKey + "_page";

    public override Task<Screen> RenderAsync(FlowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        IReadOnlyList<SelectOption> options = Options(context);
        HashSet<long> chosen = [.. context.Draft.GetList<long>(DraftKey)];
        int pages = Math.Max(1, (options.Count + PageSize - 1) / PageSize);
        int page = Math.Clamp(context.Draft.Get<int>(PageKey), 0, pages - 1);

        List<ScreenOption> ticks =
        [
            .. options.Skip(page * PageSize).Take(PageSize).Select(option => ScreenOption.Literal(
                ToggleAction + option.Id.ToString(CultureInfo.InvariantCulture),
                (chosen.Contains(option.Id) ? "✅ " : "▫️ ") + option.Caption)),
        ];

        List<ScreenOption> paging = [];
        if (pages > 1)
        {
            if (page > 0)
            {
                paging.Add(context.Option(BackPageAction, "list.previous"));
            }

            if (page < pages - 1)
            {
                paging.Add(context.Option(NextPageAction, "list.next"));
            }
        }

        List<ScreenOption> finish = [];
        if (options.Count > 0)
        {
            finish.Add(context.Option(AllAction, "select.all"));
        }

        finish.Add(ScreenOption.Literal(
            DoneAction,
            context.Text("select.done", chosen.Count.ToString(CultureInfo.InvariantCulture))));

        Screen screen = new(
            Where(context, ModuleCode, WhatKey),
            context.Text(WhatKey),
            context.Text(WhatKey + ".next"))
        {
            Details = options.Count == 0 ? [context.Text("select.empty")] : [],
        };

        if (!Inline)
        {
            return Task.FromResult(screen with { Keyboard = ScreenKeyboard.Pairs([.. ticks, .. paging, .. finish]) });
        }

        List<IReadOnlyList<ScreenButton>> rows = [.. InlineButtons.Pairs(ticks.Select(Button))];
        if (paging.Count > 0)
        {
            rows.Add([.. paging.Select(Button)]);
        }

        rows.Add([.. finish.Select(Button)]);
        rows.Add(InlineButtons.Navigation(context));
        return Task.FromResult(screen with { Inline = rows, Keyboard = ScreenKeyboard.Pairs([]) });

        static ScreenButton Button(ScreenOption option) => InlineButtons.Step(option.Caption, option.Action);
    }

    public override async Task<StepResult> HandleAsync(FlowContext context, Input input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(input);

        string? action = input.Button;
        IReadOnlyList<SelectOption> options = Options(context);

        if (action == DoneAction)
        {
            List<long> chosen = [.. context.Draft.GetList<long>(DraftKey)];
            if (chosen.Count < Minimum)
            {
                return StepResult.Stay(context.Text("select.too_few", Minimum.ToString(CultureInfo.InvariantCulture)));
            }

            if (OnDone is not null && await OnDone(context, cancellationToken).ConfigureAwait(false) is { } refused)
            {
                return StepResult.Stay(refused);
            }

            context.Draft.Remove(PageKey);
            return Advance();
        }

        if (action == AllAction)
        {
            // «Усі» is a toggle: pressing it when everything is already ticked clears the list, which is the only
            // way to unpick a long one without twenty presses.
            HashSet<long> chosen = [.. context.Draft.GetList<long>(DraftKey)];
            bool everything = options.Count > 0 && options.All(option => chosen.Contains(option.Id));
            context.Draft.SetList(DraftKey, everything ? [] : options.Select(static option => option.Id).ToList());
            return StepResult.Redraw();
        }

        if (action is NextPageAction or BackPageAction)
        {
            int pages = Math.Max(1, (options.Count + PageSize - 1) / PageSize);
            int page = Math.Clamp(context.Draft.Get<int>(PageKey) + (action == NextPageAction ? 1 : -1), 0, pages - 1);
            context.Draft.Set(PageKey, page);
            return StepResult.Redraw();
        }

        if (action is { } toggled
            && toggled.StartsWith(ToggleAction, StringComparison.Ordinal)
            && long.TryParse(toggled[ToggleAction.Length..], CultureInfo.InvariantCulture, out long id)
            && options.Any(option => option.Id == id))
        {
            List<long> chosen = [.. context.Draft.GetList<long>(DraftKey)];
            if (!chosen.Remove(id))
            {
                chosen.Add(id);
            }

            context.Draft.SetList(DraftKey, chosen);
            return StepResult.Redraw();
        }

        return StepResult.Stay(context.Text(WhatKey + ".hint"));
    }
}

/// <summary>One row of a <see cref="MultiSelectStep"/>: what it is and what it says.</summary>
/// <param name="Id">The value that ends up in the draft.</param>
/// <param name="Caption">What the person reads, already in their language.</param>
public sealed record SelectOption(long Id, string Caption);
