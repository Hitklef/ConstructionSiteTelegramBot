using System.Text.Json;
using System.Text.Json.Serialization;
using IBK.Bots.Core.Abstractions.Conversation;

namespace IBK.Bots.Core.Conversation;

/// <summary>
/// A conversation put aside while another flow runs on top of it (part 13: a correction opened from a card). It is
/// stored inside the interrupting flow's draft under <see cref="Key"/> — a chat still has one row — and restored when
/// that flow finishes, step, answers and navigation stack included. Nothing else about the person is kept: the bot,
/// the chat and the person come from the row that carries it.
/// </summary>
public sealed record SuspendedConversation(
    [property: JsonPropertyName("module")] string ModuleCode,
    [property: JsonPropertyName("flow")] string FlowCode,
    [property: JsonPropertyName("step")] string StepCode,
    [property: JsonPropertyName("draft")] string Draft,
    [property: JsonPropertyName("stack")] IReadOnlyList<string> Stack,
    [property: JsonPropertyName("started_at")] DateTimeOffset StartedAt,
    [property: JsonPropertyName("question")] PendingQuestion? Question)
{
    /// <summary>The draft key the interrupting flow carries it under; two underscores so no module step ever uses it.</summary>
    public const string Key = "__suspended";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static SuspendedConversation From(DraftState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return new SuspendedConversation(state.ModuleCode, state.FlowCode, state.StepCode, state.Draft.ToJson(), [.. state.Stack], state.StartedAt, state.Question);
    }

    /// <summary>The state as it was, for the same chat; the screen message is not remembered — the next screen is sent anew.</summary>
    public DraftState Restore(string bot, long chatId, long userId)
    {
        DraftState state = new()
        {
            Bot = bot,
            ChatId = chatId,
            UserId = userId,
            ModuleCode = ModuleCode,
            FlowCode = FlowCode,
            StepCode = StepCode,
            Draft = FlowDraft.Parse(Draft),
            StartedAt = StartedAt,
            Question = Question,
        };
        state.Stack.AddRange(Stack);
        return state;
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static SuspendedConversation? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<SuspendedConversation>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
