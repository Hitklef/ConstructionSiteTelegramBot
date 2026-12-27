using System.Collections.Concurrent;
using System.Text.Json;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Data.Conversation;

namespace IBK.Bots.Core.Conversation;

/// <summary>A question the flow asked that has priority over navigation until it is answered (UI_KIT §4).</summary>
/// <param name="Question">What was asked, already in the person's language.</param>
/// <param name="ReturnStep">The step to go back to once it is answered.</param>
/// <param name="AskedAt">When it was asked; the reminder is measured from here.</param>
/// <param name="Reminded">Whether the one reminder has already been sent.</param>
public sealed record PendingQuestion(string Question, string ReturnStep, DateTimeOffset AskedAt, bool Reminded = false);

/// <summary>What one chat is in the middle of, in memory.</summary>
public sealed class DraftState
{
    public required string Bot { get; init; }

    public required long ChatId { get; init; }

    public long? UserId { get; set; }

    public required string ModuleCode { get; set; }

    public required string FlowCode { get; set; }

    public required string StepCode { get; set; }

    public FlowDraft Draft { get; init; } = new();

    /// <summary>The steps behind this one, oldest first — what <c>◀️ Назад</c> walks back through.</summary>
    public List<string> Stack { get; init; } = [];

    public DateTimeOffset StartedAt { get; init; }

    public DateTimeOffset ExpiresAt { get; set; }

    public PendingQuestion? Question { get; set; }

    /// <summary>The message the current screen was sent as, so a card is edited rather than repeated.</summary>
    public int? ScreenMessageId { get; set; }

    /// <summary>
    /// The bottom keyboard this conversation last put on the phone, as its
    /// <see cref="Abstractions.Telegram.ReplyKeyboard.Signature"/> — so a screen with buttons under it does not send
    /// the same keyboard again. In memory only: after a restart it is unknown, and the next such screen sends it once
    /// more.
    /// </summary>
    public string? Keyboard { get; set; }
}

/// <summary>
/// Where the conversation's state lives (plan/08 §4). One process serves one bot, so the dictionary is the truth and
/// the table is the copy that survives a restart — but the copy is written <b>before</b> the person is answered, not
/// after, so the worst a crash can cost is the message that was being handled, never a half-finished draft that the
/// person cannot see and cannot escape.
/// The store is loaded whole at start: a few hundred rows, and from then on a lookup is a dictionary hit, which is
/// what the 5 ms budget of plan/08 §7 is made of.
/// </summary>
public sealed class DraftStore(DraftRepository repository, IOperationTimer timer, IClock clock)
{
    /// <summary>The name the write-through appears under in <c>/metrics</c> and in the digest (plan/06 §4).</summary>
    public const string SaveOperation = "core.draft_save";

    private readonly ConcurrentDictionary<(long Bot, long Chat), DraftState> _drafts = [];

    /// <summary>True once the table has been read; before that a miss still asks the database.</summary>
    public bool IsLoaded { get; private set; }

    /// <summary>How many conversations are open right now (<c>/metrics</c>, the digest).</summary>
    public int Open => _drafts.Count;

    /// <summary>
    /// Reads every unfinished conversation back into memory. Called once, after the migrations; a draft whose bot is
    /// no longer configured is left in the table and out of the cache — nobody is polling that chat anyway.
    /// </summary>
    public async Task LoadAsync(Func<long, string?> botName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(botName);

        foreach (DraftRow row in await repository.AllAsync(cancellationToken))
        {
            if (botName(row.BotId) is { } bot)
            {
                _drafts[(row.BotId, row.ChatId)] = Map(bot, row);
            }
        }

        IsLoaded = true;
    }

    /// <summary>The draft of one chat, from memory once the store is loaded and from the table before that.</summary>
    public async Task<DraftState?> FindAsync(string bot, long botId, long chatId, CancellationToken cancellationToken)
    {
        if (_drafts.TryGetValue((botId, chatId), out DraftState? cached))
        {
            return cached;
        }

        if (IsLoaded)
        {
            return null;
        }

        DraftRow? row = await repository.FindAsync(botId, chatId, cancellationToken);
        if (row is null)
        {
            return null;
        }

        DraftState state = Map(bot, row);
        _drafts[(botId, chatId)] = state;
        return state;
    }

    /// <summary>Writes the draft through to the table and keeps it in memory.</summary>
    public async Task SaveAsync(DraftState state, long botId, TimeSpan idle, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);

        DateTimeOffset now = clock.UtcNow;
        state.ExpiresAt = now + idle;
        _drafts[(botId, state.ChatId)] = state;

        // The one thing in a tap that leaves the process, so it is the one thing worth a percentile (plan/06 §4).
        using IDisposable measurement = timer.Track(SaveOperation);
        await repository.SaveAsync(
            new DraftRow(
                botId,
                state.ChatId,
                state.UserId,
                state.ModuleCode,
                state.FlowCode,
                state.StepCode,
                state.Draft.ToJson(),
                JsonSerializer.Serialize(state.Stack, DraftJson.Default.ListString),
                state.StartedAt == default ? now : state.StartedAt,
                state.ExpiresAt,
                state.Question is null ? null : JsonSerializer.Serialize(state.Question, DraftJson.Default.PendingQuestion),
                state.ScreenMessageId),
            now,
            cancellationToken);
    }

    /// <summary>
    /// Puts the cached draft of one chat back to what the table holds — the last state a step left behind and the
    /// store wrote through. The engine calls it when a step threw half-way: the step had moved the cached instance in
    /// place (values set, the step code and the stack advanced) and nothing of that reached the table, so without
    /// this the person's next message would be read against a step the database has never heard of, and a restart
    /// would put them somewhere else again (ARCHITECTURE §3, "rolls the draft back to the last committed step";
    /// built 2026-10-02). A chat with no row is simply forgotten.
    /// </summary>
    public async Task ReloadAsync(string bot, long botId, long chatId, CancellationToken cancellationToken)
    {
        DraftRow? row = await repository.FindAsync(botId, chatId, cancellationToken);
        if (row is null)
        {
            _drafts.TryRemove((botId, chatId), out _);
            return;
        }

        _drafts[(botId, chatId)] = Map(bot, row);
    }

    /// <summary>Discards the draft of one chat. <see langword="false"/> when there was nothing to discard.</summary>
    public async Task<bool> ClearAsync(long botId, long chatId, CancellationToken cancellationToken)
    {
        bool had = _drafts.TryRemove((botId, chatId), out _);
        bool deleted = await repository.DeleteAsync(botId, chatId, cancellationToken);
        return had || deleted;
    }

    /// <summary>
    /// The draft of one chat if it is already in memory, without waiting for anything. The dispatcher asks this
    /// before a handler runs, to know whose limits the update counts against, and must not block to find out.
    /// </summary>
    public DraftState? Peek(long botId, long chatId) => _drafts.GetValueOrDefault((botId, chatId));

    /// <summary>Everything open right now — what the sweeper walks once a minute.</summary>
    public IReadOnlyList<DraftState> Snapshot() => [.. _drafts.Values];

    private static DraftState Map(string bot, DraftRow row) => new()
    {
        Bot = bot,
        ChatId = row.ChatId,
        UserId = row.UserId,
        ModuleCode = row.ModuleCode,
        FlowCode = row.FlowCode,
        StepCode = row.StepCode,
        Draft = FlowDraft.Parse(row.Draft),
        Stack = Read(row.Stack),
        StartedAt = row.StartedAt,
        ExpiresAt = row.ExpiresAt,
        Question = ReadQuestion(row.PendingQuestion),
        ScreenMessageId = row.ScreenMessageId,
    };

    /// <summary>A stack this version cannot read is an empty stack, never a person stuck in a flow they cannot leave.</summary>
    private static List<string> Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize(json, DraftJson.Default.ListString) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static PendingQuestion? ReadQuestion(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(json, DraftJson.Default.PendingQuestion);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

[System.Text.Json.Serialization.JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[System.Text.Json.Serialization.JsonSerializable(typeof(List<string>))]
[System.Text.Json.Serialization.JsonSerializable(typeof(PendingQuestion))]
internal sealed partial class DraftJson : System.Text.Json.Serialization.JsonSerializerContext;
