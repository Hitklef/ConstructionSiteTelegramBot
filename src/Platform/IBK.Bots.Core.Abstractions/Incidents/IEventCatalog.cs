namespace IBK.Bots.Core.Abstractions.Incidents;

/// <summary>
/// Every code the platform and its modules can raise (plan/06 §4). Modules register theirs at startup, before anything
/// runs; after that the catalogue is read-only, so a lookup on the hot path is a dictionary hit.
/// </summary>
public interface IEventCatalog
{
    /// <summary>Adds a code; the same definition twice is fine, a different one for the same code is a mistake.</summary>
    void Register(EventDefinition definition);

    EventDefinition? Find(string code);

    IReadOnlyList<EventDefinition> All();
}

/// <summary>
/// Turns something that went wrong into the three things that must happen: a log record with a code, a message the
/// person can act on, and a line in the monitoring group (plan/06 §5). One failure, one incident, one code.
/// </summary>
public interface IIncidentService
{
    /// <summary>Records a failure and returns what to tell the person.</summary>
    Task<Incident> RecordAsync(AppError failure, IncidentContext context, CancellationToken cancellationToken = default);

    /// <summary>The same for an exception that no one expected; it becomes <see cref="CoreEvents.UnhandledFailure"/>.</summary>
    Task<Incident> RecordAsync(Exception exception, IncidentContext context, CancellationToken cancellationToken = default);

    /// <summary>The log record behind a code an admin typed in, or <see langword="null"/> when there is none.</summary>
    Task<IncidentRecord?> ResolveAsync(string code, CancellationToken cancellationToken = default);
}

/// <summary>Who and what the failure happened to; every field is optional, because a failure can happen anywhere.</summary>
/// <param name="ModuleCode">The module that was running; decides the incident prefix.</param>
/// <param name="Language">The language of the person who will read the message.</param>
/// <param name="CorrelationId">The update being handled; taken from the ambient scope when not given.</param>
/// <param name="BotId">Which bot was serving.</param>
/// <param name="TelegramUserId">The Telegram account involved, before the person is known.</param>
/// <param name="UserId">The person involved, once resolved.</param>
/// <param name="ObjectId">The construction object concerned.</param>
/// <param name="SubjectType">What it was about (<c>submission</c>, <c>report</c>, …).</param>
/// <param name="SubjectId">The id of that subject.</param>
public sealed record IncidentContext(
    string ModuleCode = ModuleCodes.Core,
    string Language = "uk",
    Guid? CorrelationId = null,
    long? BotId = null,
    long? TelegramUserId = null,
    long? UserId = null,
    long? ObjectId = null,
    string? SubjectType = null,
    long? SubjectId = null);

/// <summary>What the caller does with a recorded failure: show <see cref="UserMessage"/>, quote <see cref="Code"/>.</summary>
/// <param name="Code">The short code (<c>EX-3F7K</c>) shown to the person and in the monitoring group.</param>
/// <param name="AppLogId">The log record id the code encodes.</param>
/// <param name="UserMessage">What / what now / code — ready to send, in the person's language.</param>
/// <param name="Level">The level of the event, for the caller's own rendering decisions.</param>
public sealed record Incident(string Code, long AppLogId, string UserMessage, ErrorLevel Level);

/// <summary>A log record as an admin sees it when resolving a code (the screen is part 18).</summary>
public sealed record IncidentRecord(
    long Id,
    string Code,
    DateTimeOffset At,
    ErrorLevel Level,
    string? ModuleCode,
    string? EventCode,
    string Message,
    string? Exception,
    Guid? CorrelationId,
    long? UserId,
    long? ObjectId);
