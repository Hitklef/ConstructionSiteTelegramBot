using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data;
using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Core.MasterData;

/// <summary>
/// The write side of people (plan/05 §4). Every method validates first, writes one transaction, records the audit row
/// and refreshes the caches of every process through the table's <c>NOTIFY</c> trigger. Nothing here deletes a person:
/// deactivation is the "remove" an admin has (SECURITY §2, §7).
/// </summary>
public sealed class UserAdministration(
    IServiceScopeFactory scopes,
    MasterDataCache cache,
    IAudit audit,
    // Taken lazily: the queue is how a new administrator's monitoring-group link is sent (part 18), and asking for
    // it here rather than at the top of the graph keeps a database service out of the scheduler's dependencies.
    Lazy<IJobs> jobs,
    IClock clock) : IUserAdministration
{
    /// <summary>
    /// A person who has just become an administrator is offered the monitoring group (plan/18 §4). It is a job, not
    /// a call: the person may not have started the bot yet, in which case the job does nothing and onboarding asks
    /// for it again on binding, and a Telegram call that hangs must never hang a role grant.
    /// </summary>
    public static Abstractions.NewJob MonitoringInviteFor(long userId) =>
        new(
            Jobs.JobKinds.MonitoringInvite,
            userId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ModuleCode: ModuleCodes.Core,
            DedupeKey: "monitoring_invite:" + userId.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public async Task<Result<UserInfo>> CreateAsync(NewUser user, long? actorUserId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);

        // The phone is the identity a contact binds to; a person who arrives with their account already known
        // (Telegram's picker, 2026-10-06) needs none, and may be given one later from their card.
        string? phone = null;
        if (user.Phone is not null || user.TelegramUserId is null)
        {
            if (!PhoneNumber.TryNormalise(user.Phone, out string normalised))
            {
                return Invalid(MasterDataErrors.PhoneInvalid, $"\"{user.Phone}\" is not a phone number the bot can bind a Telegram account to.");
            }

            phone = normalised;
        }

        if (!Languages.IsSupported(user.Language))
        {
            return Invalid(MasterDataErrors.LanguageUnsupported, $"Language \"{user.Language}\" is not one of uk, en, ru.");
        }

        IReadOnlyList<string> roles = [.. user.RolesToGrant.Distinct(StringComparer.Ordinal)];
        if (roles.FirstOrDefault(static role => !RoleCodes.IsKnown(role)) is { } unknown)
        {
            return Invalid(MasterDataErrors.RoleUnknown, $"Role \"{unknown}\" does not exist.");
        }

        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        if (phone is not null && await context.Users.AnyAsync(existing => existing.Phone == phone, cancellationToken))
        {
            return Invalid(MasterDataErrors.PhoneTaken, $"{phone} already belongs to somebody; edit that person instead of creating a second one.");
        }

        // A contact card the panel was sent carries the account; one account is one person (the unique index says
        // the same, but as an exception in the middle of a save rather than as a sentence on the admin's screen).
        if (user.TelegramUserId is { } telegramId && await context.Users.AnyAsync(existing => existing.TgUserId == telegramId, cancellationToken))
        {
            return Invalid(MasterDataErrors.TelegramTaken, "This Telegram account is already bound to another person.");
        }

        User row = new()
        {
            FullName = user.FullName.Trim(),
            Phone = phone,
            Lang = user.Language,
            TgUserId = user.TelegramUserId,
            TgUsername = user.TelegramUserId is null ? null : user.TelegramUsername,
            AllObjects = user.AllObjects,
            CreatedBy = actorUserId,
        };
        context.Users.Add(row);
        await context.SaveChangesAsync(cancellationToken);

        foreach (string roleCode in roles)
        {
            context.UserRoles.Add(new UserRole { UserId = row.Id, RoleCode = roleCode, GrantedBy = actorUserId, GrantedAt = clock.UtcNow });
        }

        foreach (long objectId in user.ObjectIds ?? [])
        {
            context.UserObjects.Add(new UserObject { UserId = row.Id, ObjectId = objectId, AssignedBy = actorUserId, AssignedAt = clock.UtcNow });
        }

        await context.SaveChangesAsync(cancellationToken);
        await audit.RecordAsync(
            new AuditRecord("users.create", "users", row.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), actorUserId,
                Details: new Dictionary<string, string?>
                {
                    ["full_name"] = row.FullName,
                    ["phone"] = phone,
                    ["role"] = roles.Count == 0 ? null : string.Join(",", roles),
                    ["all_objects"] = row.AllObjects ? "true" : null,
                    ["tg_user_id"] = row.TgUserId?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                }),
            cancellationToken);

        if (roles.Contains(RoleCodes.Admin, StringComparer.Ordinal))
        {
            await jobs.Value.EnqueueAsync(MonitoringInviteFor(row.Id), cancellationToken);
        }

        return await ReloadAndReturnAsync(row.Id, cancellationToken);
    }

    public async Task<Result<UserInfo>> UpdateAsync(long userId, UserEdit edit, long? actorUserId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edit);

        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        User? row = await context.Users.FirstOrDefaultAsync(user => user.Id == userId, cancellationToken);
        if (row is null)
        {
            return NotFound(userId);
        }

        Dictionary<string, string?> changes = [];
        if (edit.FullName is { } fullName && fullName.Trim() != row.FullName)
        {
            row.FullName = fullName.Trim();
            changes["full_name"] = row.FullName;
        }

        if (edit.Language is { } language)
        {
            if (!Languages.IsSupported(language))
            {
                return Invalid(MasterDataErrors.LanguageUnsupported, $"Language \"{language}\" is not one of uk, en, ru.");
            }

            row.Lang = language;
            changes["lang"] = language;
        }

        if (edit.TelegramUsername is { } username && username != row.TgUsername)
        {
            row.TgUsername = username;
            changes["tg_username"] = username;
        }

        if (edit.Phone is { } newPhone)
        {
            if (!PhoneNumber.TryNormalise(newPhone, out string phone))
            {
                return Invalid(MasterDataErrors.PhoneInvalid, $"\"{newPhone}\" is not a phone number the bot can bind a Telegram account to.");
            }

            if (phone != row.Phone)
            {
                if (await context.Users.AnyAsync(existing => existing.Phone == phone && existing.Id != userId, cancellationToken))
                {
                    return Invalid(MasterDataErrors.PhoneTaken, $"{phone} already belongs to somebody else.");
                }

                row.Phone = phone;
                changes["phone"] = phone;
            }
        }

        if (changes.Count == 0)
        {
            return Result.Ok(cache.Snapshot.UserById(userId)!);
        }

        await context.SaveChangesAsync(cancellationToken);
        await audit.RecordAsync(new AuditRecord("users.update", "users", Key(userId), actorUserId, Details: changes), cancellationToken);
        return await ReloadAndReturnAsync(userId, cancellationToken);
    }

    /// <summary>
    /// One more role, beside the ones held — the foremen import's first grant, and a role given back. Idempotent: a
    /// role held already is not a failure, because an import that runs twice must not have to know.
    /// </summary>
    public async Task<Result<UserInfo>> GrantRoleAsync(long userId, string roleCode, long? actorUserId, CancellationToken cancellationToken = default)
    {
        if (!RoleCodes.IsKnown(roleCode))
        {
            return Invalid(MasterDataErrors.RoleUnknown, $"Role \"{roleCode}\" does not exist.");
        }

        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        if (!await context.Users.AnyAsync(user => user.Id == userId, cancellationToken))
        {
            return NotFound(userId);
        }

        List<UserRole> links = await context.UserRoles.Where(link => link.UserId == userId).ToListAsync(cancellationToken);
        if (links.Exists(link => link.RoleCode == roleCode && link.RevokedAt is null))
        {
            return await ReloadAndReturnAsync(userId, cancellationToken);
        }

        Grant(context, links, userId, roleCode, actorUserId);
        await context.SaveChangesAsync(cancellationToken);
        await audit.RecordAsync(
            new AuditRecord("users.grant_role", "users", Key(userId), actorUserId, Details: new Dictionary<string, string?> { ["role"] = roleCode }),
            cancellationToken);

        if (roleCode == RoleCodes.Admin)
        {
            await jobs.Value.EnqueueAsync(MonitoringInviteFor(userId), cancellationToken);
        }

        return await ReloadAndReturnAsync(userId, cancellationToken);
    }

    /// <summary>
    /// The roles become exactly these (owner's decision 2026-09-28: several per person, set from the panel). What is
    /// taken away keeps its row — the table forbids deleting, and "who took it and when" belongs beside "who gave it".
    /// </summary>
    public async Task<Result<UserInfo>> SetRolesAsync(long userId, IReadOnlyList<string> roleCodes, long? actorUserId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(roleCodes);

        HashSet<string> wanted = new(roleCodes, StringComparer.Ordinal);
        if (wanted.Count == 0)
        {
            return Invalid(MasterDataErrors.RolesEmpty, "A person keeps at least one role; switch them off instead.");
        }

        if (wanted.FirstOrDefault(static role => !RoleCodes.IsKnown(role)) is { } unknown)
        {
            return Invalid(MasterDataErrors.RoleUnknown, $"Role \"{unknown}\" does not exist.");
        }

        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        if (!await context.Users.AnyAsync(user => user.Id == userId, cancellationToken))
        {
            return NotFound(userId);
        }

        List<UserRole> links = await context.UserRoles.Where(link => link.UserId == userId).ToListAsync(cancellationToken);
        HashSet<string> held = [.. links.Where(static link => link.RevokedAt is null).Select(static link => link.RoleCode)];

        // The panel an administrator would need to give the role back is the panel this takes away from them.
        if (actorUserId == userId && held.Contains(RoleCodes.Admin) && !wanted.Contains(RoleCodes.Admin))
        {
            return Invalid(MasterDataErrors.CannotDropOwnAdmin, "An administrator cannot take the admin role from themselves; another administrator can.");
        }

        string[] added = [.. RoleCodes.All.Where(role => wanted.Contains(role) && !held.Contains(role))];
        string[] removed = [.. RoleCodes.All.Where(role => held.Contains(role) && !wanted.Contains(role))];
        if (added.Length == 0 && removed.Length == 0)
        {
            return await ReloadAndReturnAsync(userId, cancellationToken);
        }

        foreach (string role in added)
        {
            Grant(context, links, userId, role, actorUserId);
        }

        foreach (UserRole link in links.Where(link => removed.Contains(link.RoleCode, StringComparer.Ordinal)))
        {
            link.RevokedAt = clock.UtcNow;
            link.RevokedBy = actorUserId;
        }

        await context.SaveChangesAsync(cancellationToken);
        await audit.RecordAsync(
            new AuditRecord("users.set_roles", "users", Key(userId), actorUserId,
                Details: new Dictionary<string, string?>
                {
                    ["roles"] = string.Join(",", RoleCodes.All.Where(wanted.Contains)),
                    ["added"] = added.Length == 0 ? null : string.Join(",", added),
                    ["removed"] = removed.Length == 0 ? null : string.Join(",", removed),
                }),
            cancellationToken);

        if (added.Contains(RoleCodes.Admin, StringComparer.Ordinal))
        {
            await jobs.Value.EnqueueAsync(MonitoringInviteFor(userId), cancellationToken);
        }

        return await ReloadAndReturnAsync(userId, cancellationToken);
    }

    public async Task<Result<UserInfo>> SetAllObjectsAsync(long userId, bool allObjects, long? actorUserId, CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        User? row = await context.Users.FirstOrDefaultAsync(user => user.Id == userId, cancellationToken);
        if (row is null)
        {
            return NotFound(userId);
        }

        if (row.AllObjects == allObjects)
        {
            return Result.Ok(cache.Snapshot.UserById(userId)!);
        }

        row.AllObjects = allObjects;
        await context.SaveChangesAsync(cancellationToken);
        await audit.RecordAsync(
            new AuditRecord("users.all_objects", "users", Key(userId), actorUserId,
                Details: new Dictionary<string, string?> { ["all_objects"] = allObjects ? "true" : "false" }),
            cancellationToken);
        return await ReloadAndReturnAsync(userId, cancellationToken);
    }

    public async Task<Result<UserInfo>> AssignObjectsAsync(long userId, IReadOnlyList<long> objectIds, long? actorUserId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(objectIds);

        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        if (!await context.Users.AnyAsync(user => user.Id == userId, cancellationToken))
        {
            return NotFound(userId);
        }

        HashSet<long> wanted = [.. objectIds];
        foreach (long objectId in wanted)
        {
            if (!await context.Objects.AnyAsync(item => item.Id == objectId, cancellationToken))
            {
                return Invalid(MasterDataErrors.ObjectNotFound, $"Object {objectId} does not exist.");
            }
        }

        List<UserObject> current = await context.UserObjects.Where(link => link.UserId == userId).ToListAsync(cancellationToken);
        // The link table is the one place the application deletes (CoreDbContext.DeletableTables): a foreman leaves a
        // site and the assignment goes away; what happened stays in the audit trail and in the module data.
        long[] removed = [.. current.Where(link => !wanted.Contains(link.ObjectId)).Select(static link => link.ObjectId).Order()];
        long[] added = [.. wanted.Where(id => !current.Exists(link => link.ObjectId == id)).Order()];

        context.UserObjects.RemoveRange(current.Where(link => removed.Contains(link.ObjectId)));
        foreach (long objectId in added)
        {
            context.UserObjects.Add(new UserObject { UserId = userId, ObjectId = objectId, AssignedBy = actorUserId, AssignedAt = clock.UtcNow });
        }

        await context.SaveChangesAsync(cancellationToken);

        // The removals are written out, not left to be inferred by comparing this row with the one before it. This is
        // the only business table the application deletes from, so the audit row is the whole record of what went.
        await audit.RecordAsync(
            new AuditRecord("users.assign_objects", "users", Key(userId), actorUserId,
                Details: new Dictionary<string, string?>
                {
                    ["objects"] = string.Join(",", wanted.Order()),
                    ["added"] = added.Length == 0 ? null : string.Join(",", added),
                    ["removed"] = removed.Length == 0 ? null : string.Join(",", removed),
                }),
            cancellationToken);
        return await ReloadAndReturnAsync(userId, cancellationToken);
    }

    public async Task<Result<UserInfo>> SetActiveAsync(long userId, bool isActive, long? actorUserId, CancellationToken cancellationToken = default)
    {
        if (!isActive && actorUserId == userId)
        {
            return Invalid(MasterDataErrors.CannotDisableSelf, "Nobody switches themselves off; another administrator can.");
        }

        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        User? row = await context.Users.FirstOrDefaultAsync(user => user.Id == userId, cancellationToken);
        if (row is null)
        {
            return NotFound(userId);
        }

        row.IsActive = isActive;
        row.DeactivatedAt = isActive ? null : clock.UtcNow;
        row.DeactivatedBy = isActive ? null : actorUserId;
        await context.SaveChangesAsync(cancellationToken);
        await audit.RecordAsync(new AuditRecord(isActive ? "users.activate" : "users.deactivate", "users", Key(userId), actorUserId), cancellationToken);
        return await ReloadAndReturnAsync(userId, cancellationToken);
    }

    /// <summary>
    /// The last step of onboarding (part 08): the person shared their contact, so the Telegram account is bound to the
    /// row an admin created. An account already bound to somebody else is refused — one Telegram id, one person.
    /// </summary>
    public async Task<Result<UserInfo>> BindTelegramAsync(string phone, long telegramUserId, string? telegramUsername, CancellationToken cancellationToken = default)
    {
        if (!PhoneNumber.TryNormalise(phone, out string normalised))
        {
            return Invalid(MasterDataErrors.PhoneInvalid, $"\"{phone}\" is not a phone number the bot can bind a Telegram account to.");
        }

        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        User? row = await context.Users.FirstOrDefaultAsync(user => user.Phone == normalised, cancellationToken);
        if (row is null)
        {
            return Result.Fail<UserInfo>(new AppError(MasterDataErrors.UserNotFound, ErrorLevel.Error, $"Nobody is registered with {normalised}."));
        }

        User? boundElsewhere = await context.Users.FirstOrDefaultAsync(user => user.TgUserId == telegramUserId && user.Id != row.Id, cancellationToken);
        if (boundElsewhere is not null)
        {
            return Invalid(MasterDataErrors.PhoneTaken, $"This Telegram account is already bound to another person ({boundElsewhere.FullName}).");
        }

        row.TgUserId = telegramUserId;
        row.TgUsername = telegramUsername;
        row.BotBlockedAt = null;
        await context.SaveChangesAsync(cancellationToken);
        await audit.RecordAsync(
            new AuditRecord("users.bind_telegram", "users", Key(row.Id), row.Id,
                Details: new Dictionary<string, string?> { ["tg_user_id"] = telegramUserId.ToString(System.Globalization.CultureInfo.InvariantCulture) }),
            cancellationToken);
        return await ReloadAndReturnAsync(row.Id, cancellationToken);
    }

    public async Task<Result> SetBotBlockedAsync(long userId, bool blocked, CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        User? row = await context.Users.FirstOrDefaultAsync(user => user.Id == userId, cancellationToken);
        if (row is null)
        {
            return new AppError(MasterDataErrors.UserNotFound, ErrorLevel.Error, $"User {userId} does not exist.");
        }

        DateTimeOffset? blockedAt = blocked ? clock.UtcNow : null;
        if (row.BotBlockedAt == blockedAt || (blocked && row.BotBlockedAt is not null))
        {
            return Result.Ok();
        }

        row.BotBlockedAt = blockedAt;
        await context.SaveChangesAsync(cancellationToken);
        await cache.ReloadAsync(cancellationToken);
        return Result.Ok();
    }

    private static string Key(long userId) => userId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The role again if its row is there (revoked), a new row if it never was.</summary>
    private void Grant(CoreDbContext context, List<UserRole> links, long userId, string roleCode, long? actorUserId)
    {
        if (links.Find(link => link.RoleCode == roleCode) is { } revoked)
        {
            revoked.RevokedAt = null;
            revoked.RevokedBy = null;
            revoked.GrantedAt = clock.UtcNow;
            revoked.GrantedBy = actorUserId;
            return;
        }

        UserRole link = new() { UserId = userId, RoleCode = roleCode, GrantedBy = actorUserId, GrantedAt = clock.UtcNow };
        links.Add(link);
        context.UserRoles.Add(link);
    }

    private static Result<UserInfo> Invalid(string code, string detail) =>
        Result.Fail<UserInfo>(new AppError(code, ErrorLevel.Error, detail));

    private static Result<UserInfo> NotFound(long userId) =>
        Result.Fail<UserInfo>(new AppError(MasterDataErrors.UserNotFound, ErrorLevel.Error, $"User {userId} does not exist."));

    /// <summary>
    /// The caller gets the person as everybody else will see them. The local cache is reloaded right away instead of
    /// waiting for the notification, so an admin screen never shows the value it just replaced.
    /// </summary>
    private async Task<Result<UserInfo>> ReloadAndReturnAsync(long userId, CancellationToken cancellationToken)
    {
        await cache.ReloadAsync(cancellationToken);
        return cache.Snapshot.UserById(userId) is { } user ? Result.Ok(user) : NotFound(userId);
    }
}
