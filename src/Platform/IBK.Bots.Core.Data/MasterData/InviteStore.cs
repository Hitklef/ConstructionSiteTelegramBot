using System.Security.Cryptography;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IBK.Bots.Core.Data.MasterData;

/// <summary>
/// The invitations table (plan/18 §4). It is small and it is the only code that talks to <c>core.invites</c>.
/// <para>
/// The code is 80 bits of randomness written in the same Crockford alphabet as an incident code — not because a
/// person has to read one back (they follow a link) but because a code that cannot contain <c>I</c>, <c>O</c> or
/// <c>U</c> also cannot be read out over the phone wrongly, and somebody will eventually read one out over the phone.
/// It is not a credential: it names a row, and the phone is still checked.
/// </para>
/// </summary>
public sealed class InviteStore(IServiceScopeFactory scopes, IClock clock) : IInvites
{
    /// <summary>Sixteen characters of Crockford base32 — eighty bits, which is not guessable inside seven days.</summary>
    private const int CodeLength = 16;

    private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>
    /// The context is scoped and everything that asks for invitations is a singleton, so each call opens its own
    /// scope — the same arrangement <c>UserAdministration</c> uses, and the reason the Host's scope validation
    /// passes. A store that held one context would also be a store that shared one change tracker across the
    /// process, which for a table written from both the panel and onboarding is not something to share.
    /// </summary>
    private static CoreDbContext Context(IServiceScope scope) => scope.ServiceProvider.GetRequiredService<CoreDbContext>();

    public async Task<Result<Invite>> IssueAsync(long userId, long? actorUserId, CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = Context(scope);

        User? user = await context.Users.FirstOrDefaultAsync(row => row.Id == userId, cancellationToken)
            .ConfigureAwait(false);
        if (user is null)
        {
            return Result.Fail<Invite>(new AppError(InviteErrors.UserNotFound, ErrorLevel.Error, "There is no such person."));
        }

        if (user.TgUserId is not null)
        {
            return Result.Fail<Invite>(new AppError(
                InviteErrors.AlreadyBound,
                ErrorLevel.Error,
                "This person has already started the bot; an invitation would not do anything."));
        }

        DateTimeOffset now = clock.UtcNow;

        // Re-issuing means the old link stops working. An administrator who presses «надіслати ще раз» is usually
        // doing it because the first one went astray, and two live links to one row is one more than anybody wants.
        List<InviteRow> outstanding = await context.Invites
            .Where(row => row.UserId == userId && row.UsedAt == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (InviteRow spent in outstanding)
        {
            spent.UsedAt = now;
        }

        InviteRow invite = new()
        {
            Code = NewCode(),
            UserId = userId,
            CreatedBy = actorUserId,
            CreatedAt = now,
            ExpiresAt = now + Invite.Lifetime,
        };

        context.Invites.Add(invite);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Map(invite);
    }

    public async Task<Invite?> OutstandingAsync(long userId, CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = Context(scope);

        DateTimeOffset now = clock.UtcNow;
        InviteRow? row = await context.Invites
            .Where(invite => invite.UserId == userId && invite.UsedAt == null && invite.ExpiresAt > now)
            .OrderByDescending(invite => invite.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return row is null ? null : Map(row);
    }

    public async Task<Invite?> FindAsync(string code, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(code);

        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = Context(scope);

        DateTimeOffset now = clock.UtcNow;
        InviteRow? row = await context.Invites
            .FirstOrDefaultAsync(invite => invite.Code == code, cancellationToken)
            .ConfigureAwait(false);

        // Spent, expired or invented: all three read the same from here, and all three lead to ordinary onboarding.
        // The link was only ever a shortcut to a row, and the phone is what decides.
        return row is null || row.UsedAt is not null || row.ExpiresAt <= now ? null : Map(row);
    }

    public async Task<Invite?> AcceptAsync(long userId, CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = scopes.CreateScope();
        CoreDbContext context = Context(scope);

        DateTimeOffset now = clock.UtcNow;
        InviteRow? row = await context.Invites
            .Where(invite => invite.UserId == userId && invite.UsedAt == null && invite.ExpiresAt > now)
            .OrderByDescending(invite => invite.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }

        row.UsedAt = now;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Map(row);
    }

    private static Invite Map(InviteRow row) =>
        new(row.Id, row.Code, row.UserId, row.CreatedBy, row.CreatedAt, row.ExpiresAt, row.UsedAt);

    private static string NewCode()
    {
        Span<byte> bytes = stackalloc byte[CodeLength];
        RandomNumberGenerator.Fill(bytes);
        Span<char> code = stackalloc char[CodeLength];
        for (int at = 0; at < CodeLength; at++)
        {
            code[at] = Alphabet[bytes[at] % Alphabet.Length];
        }

        return new string(code);
    }
}
