using System.Text.Json;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data;
using IBK.Bots.Core.Data.Entities;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Core.MasterData;

/// <summary>
/// Writes the business trail (SECURITY §2). One row per mutation, on the application connection, in its own scope so
/// that an audit write never joins the caller's transaction and never fails the action it describes.
/// </summary>
public sealed class AuditWriter(IServiceScopeFactory scopes, IClock clock) : IAudit
{
    public async Task RecordAsync(AuditRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);

        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        context.AuditLog.Add(new AuditLogEntry
        {
            At = clock.UtcNow,
            ActorUserId = record.ActorUserId,
            ActorRole = record.ActorRole,
            ModuleCode = record.ModuleCode,
            Action = record.Action,
            Entity = record.Entity,
            EntityId = record.EntityId,
            ObjectId = record.ObjectId,
            Details = record.Details is { Count: > 0 } details ? JsonSerializer.Serialize(details) : null,
            CorrelationId = record.CorrelationId,
        });
        await context.SaveChangesAsync(cancellationToken);
    }
}
