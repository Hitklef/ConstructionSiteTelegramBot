using System.Text.Json;
using System.Text.Json.Nodes;
using IBK.Bots.Core.Abstractions.Localization;
using IBK.Bots.Core.Abstractions.MasterData;

namespace IBK.Bots.Core.Abstractions.Conversation;

/// <summary>
/// Everything a step is allowed to know (UI_KIT §6). It deliberately does not include a way to send a message: a step
/// returns a <see cref="Screen"/> and the engine decides what reaches Telegram, which is what makes a flow testable
/// without a bot and re-renderable after a restart.
/// </summary>
/// <param name="Bot">The bot instance serving this chat.</param>
/// <param name="ChatId">Where the conversation is happening.</param>
/// <param name="User">Who it is with; never <see langword="null"/> inside a flow (onboarding runs before).</param>
/// <param name="Language">Their language — uk, en or ru.</param>
/// <param name="Draft">The flow's own state; see <see cref="FlowDraft"/>.</param>
/// <param name="Settings">The settings tier, for the policies a flow depends on.</param>
/// <param name="Objects">The object directory, for names and permissions.</param>
/// <param name="Texts">Every word the person reads comes from here.</param>
/// <param name="Clock">The time, so a flow can be tested at any hour.</param>
public sealed record FlowContext(
    string Bot,
    long ChatId,
    UserInfo User,
    string Language,
    FlowDraft Draft,
    ISettings Settings,
    IObjectDirectory Objects,
    ITexts Texts,
    IClock Clock)
{
    /// <summary>
    /// The construction object this flow is about, once a step has chosen one. It is called <c>Site</c> in code
    /// because "object" is the root of the type system; the word people use is unchanged (plan/05 did the same).
    /// </summary>
    public ObjectInfo? Site => Draft.ObjectId is { } id ? Objects.FindById(id) : null;

    /// <summary>A text of the person's language, with its arguments filled in.</summary>
    public string Text(string key, params object?[] arguments) => Texts.Resolve(key, Language, arguments);

    /// <summary>The effective value of a setting for this person and this object (user → object → global).</summary>
    public T Setting<T>(string key) => Settings.Resolve<T>(key, User.Id, Draft.ObjectId);

    /// <summary>A button of this screen whose caption comes from a resource key, so every language is understood.</summary>
    public ScreenOption Option(string action, string key, params object?[] arguments) =>
        new(action, Text(key, arguments), key);

    /// <summary>
    /// <see langword="true"/> while a step is being entered because ◀️ Назад brought the person back to it, rather
    /// than because the flow moved on to it. A step that keeps its own place in the draft — the report wizard, whose
    /// one screen serves several questions — moves that place back when it sees this; every other step ignores it.
    /// </summary>
    public bool Returning { get; init; }

    /// <summary>What the step asked and must have answered before anything else happens; see <see cref="Ask"/>.</summary>
    public PendingAsk? Asked { get; private set; }

    /// <summary>
    /// Asks something that takes priority over navigation until it is answered (UI_KIT §4). The engine stores it with
    /// the draft, sends one reminder after <c>clarification.reminder_minutes</c>, and clears it as soon as the step
    /// moves on — so a module cannot leave a person holding a question nobody remembers asking.
    /// </summary>
    public void Ask(string question, string returnStep) => Asked = new PendingAsk(question, returnStep);
}

/// <summary>A question a step is waiting for the answer to.</summary>
/// <param name="Question">What was asked, already in the person's language.</param>
/// <param name="ReturnStep">Where the flow continues once it is answered.</param>
public sealed record PendingAsk(string Question, string ReturnStep);

/// <summary>
/// The state of one conversation, as it is stored (DB_SCHEMA §1.4 <c>dialog_drafts.draft</c>). It is a JSON object
/// rather than a typed payload on purpose: the row is shared by every module, the admin screen of part 18 reads it
/// without knowing the module's types, and a deployment that changes a flow must not be unable to read yesterday's
/// draft. Flows put their own values in by name and read them back with a default.
/// Drafts hold ids and short values, never binaries — a draft is capped at <see cref="MaximumBytes"/>.
/// </summary>
public sealed class FlowDraft
{
    /// <summary>A draft that does not fit is a draft that is being used as storage (plan/08 §8).</summary>
    public const int MaximumBytes = 32 * 1024;

    private readonly JsonObject _values;

    public FlowDraft()
        : this(new JsonObject())
    {
    }

    private FlowDraft(JsonObject values) => _values = values;

    /// <summary>
    /// Marks an <see cref="ObjectId"/> the flow was opened with rather than asked for — a reminder's button, a card,
    /// a deep link. The object picker spends the mark the first time it is entered and does not ask; ◀️ Назад back to
    /// it asks as usual, because by then the mark is gone.
    /// </summary>
    public const string PresetObjectKey = "object_preset";

    /// <summary>The object the flow is about; the object picker sets it and the breadcrumb reads it.</summary>
    public long? ObjectId
    {
        get => Get<long?>("object_id");
        set => Set("object_id", value);
    }

    /// <summary>Reads the stored JSON back; anything unreadable starts a fresh draft rather than failing a person.</summary>
    public static FlowDraft Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new FlowDraft();
        }

        try
        {
            return JsonNode.Parse(json) is JsonObject values ? new FlowDraft(values) : new FlowDraft();
        }
        catch (JsonException)
        {
            return new FlowDraft();
        }
    }

    public string ToJson() => _values.ToJsonString();

    /// <summary>Whether the draft would still fit in a row; the engine refuses a step that makes it too big.</summary>
    public bool Fits => System.Text.Encoding.UTF8.GetByteCount(ToJson()) <= MaximumBytes;

    public bool Has(string key) => _values.ContainsKey(key);

    /// <summary>The value under this name, or <see langword="default"/> when it is missing or of another shape.</summary>
    public T? Get<T>(string key)
    {
        if (!_values.TryGetPropertyValue(key, out JsonNode? node) || node is null)
        {
            return default;
        }

        try
        {
            return node.GetValue<T>();
        }
        catch (Exception exception) when (exception is InvalidOperationException or FormatException)
        {
            try
            {
                return node.Deserialize<T>();
            }
            catch (JsonException)
            {
                return default;
            }
        }
    }

    /// <summary>Stores a value; <see langword="null"/> removes it, so a draft never keeps an empty answer.</summary>
    public void Set<T>(string key, T? value)
    {
        if (value is null)
        {
            _values.Remove(key);
            return;
        }

        _values[key] = JsonValue.Create(value);
    }

    /// <summary>Stores a list of ids or short strings — the only collections a draft is allowed to hold.</summary>
    public void SetList<T>(string key, IEnumerable<T>? values)
    {
        if (values is null)
        {
            _values.Remove(key);
            return;
        }

        _values[key] = new JsonArray([.. values.Select(static value => (JsonNode?)JsonValue.Create(value))]);
    }

    public IReadOnlyList<T> GetList<T>(string key) =>
        _values.TryGetPropertyValue(key, out JsonNode? node) && node is JsonArray array
            ? [.. array.Select(item => item is null ? default! : item.GetValue<T>())]
            : [];

    public void Remove(string key) => _values.Remove(key);

    /// <summary>
    /// Puts the draft back the way it was. The engine uses it when a step's answer would not fit in a row: the
    /// person is told, and what they had filled in before is still there.
    /// </summary>
    public void Restore(string json)
    {
        _values.Clear();
        foreach (KeyValuePair<string, JsonNode?> value in Parse(json)._values.ToList())
        {
            _values[value.Key] = value.Value?.DeepClone();
        }
    }
}
