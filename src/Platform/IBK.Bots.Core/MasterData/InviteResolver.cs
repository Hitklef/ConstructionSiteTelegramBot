using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;

namespace IBK.Bots.Core.MasterData;

/// <summary>
/// What <c>/start inv_&lt;code&gt;</c> means (plan/08 §4, issued by plan/18 §4). Part 08 declared this and left it
/// unimplemented on purpose; this is the implementation, and it is deliberately thin — it answers with a phone
/// number and nothing else, because everything that decides whether somebody may be bound already happens in
/// onboarding and must keep happening there.
/// </summary>
internal sealed class InviteResolver(IInvites invites, IUserDirectory users) : IInviteResolver
{
    public async Task<string?> ResolveAsync(string code, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(code);

        Invite? invite = await invites.FindAsync(code, cancellationToken).ConfigureAwait(false);
        return invite is null ? null : users.All().FirstOrDefault(person => person.Id == invite.UserId)?.Phone;
    }
}
