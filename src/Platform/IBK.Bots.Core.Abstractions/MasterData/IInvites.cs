namespace IBK.Bots.Core.Abstractions.MasterData;

/// <summary>
/// Join invitations (plan/18 §4). Telegram cannot write to somebody who has never started the bot, so an invite is
/// not a message the platform sends — it is a link the administrator passes on by whatever means he already uses to
/// reach that person. The code in the link only says <i>which row</i> is expected; the phone is still asked for and
/// still has to match, because an invitation is a convenience and never a credential.
/// </summary>
public interface IInvites
{
    /// <summary>
    /// Issues a single-use code for a person who has not bound a Telegram account yet, replacing any code still
    /// outstanding for them — an administrator who presses «надіслати ще раз» means the old link to stop working.
    /// </summary>
    Task<Result<Invite>> IssueAsync(long userId, long? actorUserId, CancellationToken cancellationToken = default);

    /// <summary>The invite still open for this person, or null. What the card shows as "запрошено dd.MM".</summary>
    Task<Invite?> OutstandingAsync(long userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The open invitation a code names, without spending it. Opening a link is not joining: the code says which row
    /// is expected, and an invitation is spent by a binding that succeeds and by nothing else.
    /// </summary>
    Task<Invite?> FindAsync(string code, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks this person's outstanding invitation used, and says which it was so the administrator who issued it can
    /// be told. Called once, by onboarding, after a binding succeeds; null when nobody had invited them.
    /// </summary>
    Task<Invite?> AcceptAsync(long userId, CancellationToken cancellationToken = default);
}

/// <summary>One invitation.</summary>
/// <param name="Id">Its row.</param>
/// <param name="Code">What travels in the link, after <c>inv_</c>.</param>
/// <param name="UserId">The person it was issued for.</param>
/// <param name="CreatedBy">The administrator who issued it.</param>
/// <param name="CreatedAt">When.</param>
/// <param name="ExpiresAt">After which it is nothing.</param>
/// <param name="UsedAt">When it was spent, or null while it is still open.</param>
public sealed record Invite(
    long Id,
    string Code,
    long UserId,
    long? CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? UsedAt)
{
    /// <summary>How long a link lives (plan/18 §4). Long enough to reach somebody, short enough to be worth resending.</summary>
    public static TimeSpan Lifetime { get; } = TimeSpan.FromDays(7);

    /// <summary>The <c>/start</c> payload this invite travels as.</summary>
    public const string PayloadPrefix = "inv_";

    /// <summary>The payload for this invite: what goes after <c>?start=</c>.</summary>
    public string Payload => PayloadPrefix + Code;

    /// <summary>The code inside a <c>/start</c> argument, or null when the argument is not one of ours.</summary>
    public static string? CodeOf(string? payload) =>
        payload is not null && payload.StartsWith(PayloadPrefix, StringComparison.Ordinal)
            ? payload[PayloadPrefix.Length..]
            : null;

    public bool IsOpen(DateTimeOffset now) => UsedAt is null && ExpiresAt > now;
}

/// <summary>The errors invites answer with; every one is a sentence the admin screen has a text for.</summary>
public static class InviteErrors
{
    /// <summary>There is no such person.</summary>
    public const string UserNotFound = "invites.user_not_found";

    /// <summary>The person already has a Telegram account bound; an invitation would mean nothing.</summary>
    public const string AlreadyBound = "invites.already_bound";
}
