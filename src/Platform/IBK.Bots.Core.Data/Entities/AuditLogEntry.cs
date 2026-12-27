namespace IBK.Bots.Core.Data.Entities;

/// <summary>
/// <c>core.audit_log</c> (DB_SCHEMA §1.7, SECURITY §2): who changed what. Written by every mutation that goes through
/// a platform or module service, never purged, never deleted — the forbid-delete trigger guards it as well.
/// </summary>
public sealed class AuditLogEntry
{
    public long Id { get; set; }

    public DateTimeOffset At { get; set; }

    public long? ActorUserId { get; set; }

    public string? ActorRole { get; set; }

    public required string ModuleCode { get; set; }

    /// <summary>Stable, permission-like code: <c>users.create</c>, <c>settings.override.set</c>.</summary>
    public required string Action { get; set; }

    public required string Entity { get; set; }

    public string? EntityId { get; set; }

    public long? ObjectId { get; set; }

    /// <summary>What changed, as JSON.</summary>
    public string? Details { get; set; }

    public Guid? CorrelationId { get; set; }
}
