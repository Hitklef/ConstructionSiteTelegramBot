namespace IBK.Bots.Core.Abstractions.MasterData;

/// <summary>
/// The business trail (DB_SCHEMA §1.7 <c>core.audit_log</c>, SECURITY §2 "every write is attributable"): who changed
/// what, when, in which module, with the correlation id of the update that caused it. Never purged, never deleted.
/// Platform services and modules write through this one interface.
/// </summary>
public interface IAudit
{
    Task RecordAsync(AuditRecord record, CancellationToken cancellationToken = default);
}

/// <summary>One audit row.</summary>
/// <param name="Action">A stable code, permission-like: <c>users.create</c>, <c>settings.override.set</c>, <c>objects.archive</c>.</param>
/// <param name="Entity">The table or aggregate the action touched (<c>users</c>, <c>settings</c>).</param>
/// <param name="EntityId">Its key as text (ids are numbers, settings keys are strings).</param>
/// <param name="ActorUserId">The person who did it; <see langword="null"/> for the platform itself (seeders, jobs).</param>
/// <param name="ActorRole">The role they acted in, when the action required one.</param>
/// <param name="ModuleCode">Which module the action belongs to; <c>core</c> for platform actions.</param>
/// <param name="ObjectId">The construction object it concerned, when it concerned one.</param>
/// <param name="Details">Anything worth keeping: the old and the new value, the reason.</param>
/// <param name="CorrelationId">The update that caused it (part 06 fills this in everywhere).</param>
public sealed record AuditRecord(
    string Action,
    string Entity,
    string? EntityId = null,
    long? ActorUserId = null,
    string? ActorRole = null,
    string ModuleCode = ModuleCodes.Core,
    long? ObjectId = null,
    IReadOnlyDictionary<string, string?>? Details = null,
    Guid? CorrelationId = null);
