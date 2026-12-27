using System.Globalization;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data;
using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace IBK.Bots.Core.MasterData;

/// <summary>
/// The write side of construction objects (plan/05 §4). An object is archived, never deleted: its expenses, staffing
/// reports and deliveries stay readable for years, it simply stops appearing in pickers (SECURITY §7).
/// </summary>
public sealed class ObjectAdministration(
    IServiceScopeFactory scopes,
    MasterDataCache cache,
    IDatabaseConnections connections,
    IAudit audit,
    IClock clock) : IObjectAdministration
{
    public async Task<Result<ObjectInfo>> CreateAsync(NewObject constructionObject, long? actorUserId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(constructionObject);

        string code = constructionObject.Code.Trim().ToUpperInvariant();
        if (code.Length == 0 || !code.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            return Invalid(MasterDataErrors.ObjectCodeInvalid, $"\"{constructionObject.Code}\" is not a code: use letters, digits, '-' and '_' (SON, SON-2).");
        }

        if (NameTaken(constructionObject.Name, exceptId: null) is { } twin)
        {
            return Invalid(MasterDataErrors.ObjectNameTaken, $"An object is already called \"{twin.Name}\" ({twin.Code}).");
        }

        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        if (await context.Objects.AnyAsync(item => item.Code == code, cancellationToken))
        {
            return Invalid(MasterDataErrors.ObjectCodeTaken, $"Object code {code} is already used.");
        }

        ConstructionObject row = new()
        {
            Code = code,
            Name = constructionObject.Name.Trim(),
            Status = ObjectStatuses.Active,
            DriveFolderId = constructionObject.DriveFolderId,
            CreatedBy = actorUserId,
        };
        context.Objects.Add(row);
        await context.SaveChangesAsync(cancellationToken);
        await audit.RecordAsync(
            new AuditRecord("objects.create", "objects", Key(row.Id), actorUserId, ObjectId: row.Id,
                Details: new Dictionary<string, string?> { ["code"] = code, ["name"] = row.Name }),
            cancellationToken);
        return await ReloadAndReturnAsync(row.Id, cancellationToken);
    }

    public async Task<Result<ObjectInfo>> UpdateAsync(long objectId, ObjectEdit edit, long? actorUserId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);

        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        ConstructionObject? row = await context.Objects.FirstOrDefaultAsync(item => item.Id == objectId, cancellationToken);
        if (row is null)
        {
            return NotFound(objectId);
        }

        Dictionary<string, string?> changes = [];
        if (edit.Code is { } rawCode)
        {
            string code = rawCode.Trim().ToUpperInvariant();
            if (code != row.Code)
            {
                if (await context.Objects.AnyAsync(item => item.Code == code && item.Id != objectId, cancellationToken))
                {
                    return Invalid(MasterDataErrors.ObjectCodeTaken, $"Object code {code} is already used.");
                }

                row.Code = code;
                changes["code"] = code;
            }
        }

        if (edit.Name is { } name && name.Trim() != row.Name)
        {
            if (NameTaken(name, exceptId: objectId) is { } twin)
            {
                return Invalid(MasterDataErrors.ObjectNameTaken, $"An object is already called \"{twin.Name}\" ({twin.Code}).");
            }

            row.Name = name.Trim();
            changes["name"] = row.Name;
        }

        if (edit.DriveFolderId is { } folder && folder != row.DriveFolderId)
        {
            row.DriveFolderId = folder;
            changes["drive_folder_id"] = folder;
        }

        if (changes.Count == 0)
        {
            return Result.Ok(cache.Snapshot.ObjectById(objectId)!);
        }

        await context.SaveChangesAsync(cancellationToken);
        await audit.RecordAsync(new AuditRecord("objects.update", "objects", Key(objectId), actorUserId, ObjectId: objectId, Details: changes), cancellationToken);
        return await ReloadAndReturnAsync(objectId, cancellationToken);
    }

    public async Task<Result<ObjectInfo>> SetStatusAsync(long objectId, string status, long? actorUserId, CancellationToken cancellationToken = default)
    {
        if (!ObjectStatuses.IsKnown(status))
        {
            return Invalid(MasterDataErrors.ObjectStatusUnknown, $"\"{status}\" is not a status: use active or archived.");
        }

        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        ConstructionObject? row = await context.Objects.FirstOrDefaultAsync(item => item.Id == objectId, cancellationToken);
        if (row is null)
        {
            return NotFound(objectId);
        }

        row.Status = status;
        bool archived = status == ObjectStatuses.Archived;
        row.ArchivedAt = archived ? clock.UtcNow : null;
        row.ArchivedBy = archived ? actorUserId : null;
        await context.SaveChangesAsync(cancellationToken);
        await audit.RecordAsync(
            new AuditRecord(archived ? "objects.archive" : "objects.activate", "objects", Key(objectId), actorUserId, ObjectId: objectId),
            cancellationToken);
        return await ReloadAndReturnAsync(objectId, cancellationToken);
    }

    public async Task<Result<ObjectInfo>> AssignForemenAsync(long objectId, IReadOnlyList<long> userIds, long? actorUserId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userIds);

        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        if (!await context.Objects.AnyAsync(item => item.Id == objectId, cancellationToken))
        {
            return NotFound(objectId);
        }

        HashSet<long> wanted = [.. userIds];
        foreach (long userId in wanted)
        {
            if (!await context.Users.AnyAsync(user => user.Id == userId, cancellationToken))
            {
                return Invalid(MasterDataErrors.UserNotFound, $"User {userId} does not exist.");
            }
        }

        List<UserObject> current = await context.UserObjects.Where(link => link.ObjectId == objectId).ToListAsync(cancellationToken);
        context.UserObjects.RemoveRange(current.Where(link => !wanted.Contains(link.UserId)));
        foreach (long userId in wanted.Where(id => !current.Exists(link => link.UserId == id)))
        {
            context.UserObjects.Add(new UserObject { UserId = userId, ObjectId = objectId, AssignedBy = actorUserId, AssignedAt = clock.UtcNow });
        }

        await context.SaveChangesAsync(cancellationToken);
        await audit.RecordAsync(
            new AuditRecord("objects.assign_foremen", "objects", Key(objectId), actorUserId, ObjectId: objectId,
                Details: new Dictionary<string, string?> { ["users"] = string.Join(",", wanted.Order()) }),
            cancellationToken);
        return await ReloadAndReturnAsync(objectId, cancellationToken);
    }

    /// <summary>
    /// The next request number of this object (<c>SON-00045</c>, part 16): incremented and returned in one statement,
    /// so two foremen creating a request at the same second never get the same number.
    /// </summary>
    public async Task<Result<int>> NextRequestNumberAsync(long objectId, CancellationToken cancellationToken = default)
    {
        await using NpgsqlConnection connection = await connections.Runtime.OpenConnectionAsync(cancellationToken);
        await using NpgsqlCommand command = new(
            $"UPDATE {CoreDbContext.SchemaName}.objects SET request_seq = request_seq + 1 WHERE id = $1 RETURNING request_seq",
            connection);
        command.Parameters.AddWithValue(objectId);
        object? next = await command.ExecuteScalarAsync(cancellationToken);
        return next is int value
            ? Result.Ok(value)
            : Result.Fail<int>(new AppError(MasterDataErrors.ObjectNotFound, ErrorLevel.Error, $"Object {objectId} does not exist."));
    }

    /// <summary>
    /// Another object with this name, compared as people compare names — case and repeated spaces aside (owner's
    /// request 2026-09-28: a name is checked for uniqueness before it is written). Read from the cache, which every
    /// write here reloads; the archive counts, because an archived site with the same name is still the same site.
    /// </summary>
    private ObjectInfo? NameTaken(string name, long? exceptId)
    {
        string wanted = Normalised(name);
        return cache.Snapshot.Objects.FirstOrDefault(item => item.Id != exceptId && string.Equals(Normalised(item.Name), wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A name with its whitespace reduced to single spaces — «ЖК  Липки » and «ЖК Липки» are one name.</summary>
    public static string Normalised(string name) =>
        string.Join(' ', (name ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Key(long objectId) => objectId.ToString(CultureInfo.InvariantCulture);

    private static Result<ObjectInfo> Invalid(string code, string detail) =>
        Result.Fail<ObjectInfo>(new AppError(code, ErrorLevel.Error, detail));

    private static Result<ObjectInfo> NotFound(long objectId) =>
        Result.Fail<ObjectInfo>(new AppError(MasterDataErrors.ObjectNotFound, ErrorLevel.Error, $"Object {objectId} does not exist."));

    private async Task<Result<ObjectInfo>> ReloadAndReturnAsync(long objectId, CancellationToken cancellationToken)
    {
        await cache.ReloadAsync(cancellationToken);
        return cache.Snapshot.ObjectById(objectId) is { } item ? Result.Ok(item) : NotFound(objectId);
    }
}
