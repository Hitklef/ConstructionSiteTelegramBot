using System.Globalization;
using System.Text.Json;
using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.Incidents;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Data.Approvals;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace IBK.Bots.Core.Approvals;

/// <summary>
/// The decision itself (plan/25 §4). Core owns three things a module must never have to get right: who is allowed to
/// decide, who got there first, and that a decision announced is a decision applied.
/// <list type="bullet">
/// <item><b>Who</b> — the person pressing is checked against the row's role or named assignee, never against the
/// payload they sent (SECURITY §3-§4).</item>
/// <item><b>First</b> — the status change is one <c>UPDATE … WHERE status = 'pending'</c>. The second press of two
/// simultaneous ones changes nothing and is told, by name, who decided.</item>
/// <item><b>All or nothing</b> — the module's <c>ApplyAsync</c> runs on Core's own connection inside Core's own
/// transaction (A06). A process killed between the status and the module's write leaves neither.</item>
/// </list>
/// What a card says and what a verdict changes belong to the module; everything above belongs here, once.
/// </summary>
public sealed partial class ApprovalService(
    ApprovalStore store,
    ApprovalHandlerRegistry handlers,
    IApprovalNotifier notifier,
    IUserDirectory users,
    IClock clock,
    ILogger<ApprovalService> logger) : IApprovals
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<Result<Approval>> RequestAsync(ApprovalRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!handlers.IsKnown(request.Kind))
        {
            return Fail(ApprovalErrors.KindUnknown, $"No module in this build handles the approval kind \"{request.Kind}\".");
        }

        if (!RoleCodes.IsKnown(request.AssignedRole))
        {
            return Fail(ApprovalErrors.RoleUnknown, $"\"{request.AssignedRole}\" is not one of the platform's roles.");
        }

        DateTimeOffset now = clock.UtcNow;
        Approval approval = await store.InsertAsync(
            request with { CorrelationId = request.CorrelationId == Guid.Empty ? CorrelationScope.Id ?? Guid.Empty : request.CorrelationId },
            now,
            cancellationToken);

        await store.RecordEventAsync(
            approval.Id,
            request.RequestedBy,
            ApprovalActions.Requested,
            Details(new Dictionary<string, string> { ["role"] = approval.AssignedRole }),
            now,
            cancellationToken);

        LogRequested(logger, approval.Kind, approval.Id, approval.AssignedRole);
        await notifier.AnnounceAsync(approval, cancellationToken);
        return approval;
    }

    public async Task<Result<Approval>> DecideAsync(
        long approvalId,
        ApprovalDecision decision,
        long actorUserId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(decision);

        if (await store.FindAsync(approvalId, cancellationToken) is not { } approval)
        {
            return Fail(ApprovalErrors.NotFound, $"There is no approval {approvalId.ToString(CultureInfo.InvariantCulture)}.");
        }

        if (Refuse(approval, decision, actorUserId) is { } refusal)
        {
            return refusal;
        }

        if (handlers.Find(approval.Kind) is not { } handler)
        {
            return Fail(ApprovalErrors.KindUnknown, $"No module in this build handles the approval kind \"{approval.Kind}\".");
        }

        // The module's own veto, before anything is written: a document that cannot be posted whole is not posted at all.
        if (users.FindById(actorUserId) is { } actor && await handler.RefuseAsync(approval, decision, actor, cancellationToken) is { } why)
        {
            LogRefusedByModule(logger, approval.Kind, approvalId, why);
            return Fail(ApprovalErrors.Refused, why);
        }

        DateTimeOffset now = clock.UtcNow;
        string status = decision.Status();
        (NpgsqlConnection connection, NpgsqlTransaction transaction) = await store.BeginAsync(cancellationToken);
        Approval decided;
        try
        {
            // The race, and its answer: whoever this UPDATE matches is the one who decided.
            if (await ApprovalStore.DecideAsync(
                    connection, transaction, approvalId, status, actorUserId,
                    JsonSerializer.Serialize(decision, Json), decision.Comment, now, cancellationToken) is not { } taken)
            {
                return await AlreadyDecidedAsync(approvalId, cancellationToken);
            }

            decided = taken;

            // Inside the same transaction on purpose: a decision announced and not applied is the one outcome this
            // mechanism may never produce, and that is only true if both halves commit together.
            await handler.ApplyAsync(
                new ApprovalContext
                {
                    Approval = decided,
                    Decision = decision,
                    ActorUserId = actorUserId,
                    Connection = connection,
                    Transaction = transaction,
                },
                cancellationToken);

            await store.RecordEventAsync(
                approvalId,
                actorUserId,
                ApprovalActions.Decided,
                Details(new Dictionary<string, string>
                {
                    ["status"] = status,
                    ["items"] = (decision.Items?.Count ?? 0).ToString(CultureInfo.InvariantCulture),
                }),
                now,
                cancellationToken,
                connection,
                transaction);

            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            await transaction.DisposeAsync();
            await connection.DisposeAsync();
        }

        LogDecided(logger, approval.Kind, approvalId, status, actorUserId);

        // After the commit: the decision is already true, and a message that fails to queue must not undo it. The
        // outbox retries on its own, which is exactly the guarantee wanted here and not the one a rollback gives.
        await notifier.SettleAsync(decided, actorUserId, cancellationToken);
        return decided;
    }

    public async Task<Result<Approval>> CancelAsync(long approvalId, long? actorUserId, CancellationToken cancellationToken = default)
    {
        DateTimeOffset now = clock.UtcNow;
        if (await store.CancelAsync(approvalId, comment: null, now, cancellationToken) is not { } cancelled)
        {
            return await AlreadyDecidedAsync(approvalId, cancellationToken);
        }

        await store.RecordEventAsync(approvalId, actorUserId, ApprovalActions.Cancelled, null, now, cancellationToken);
        LogCancelled(logger, cancelled.Kind, approvalId);
        await notifier.SettleAsync(cancelled, actorUserId, cancellationToken);
        return cancelled;
    }

    public Task<Approval?> FindAsync(long approvalId, CancellationToken cancellationToken = default) =>
        store.FindAsync(approvalId, cancellationToken);

    public Task<IReadOnlyList<Approval>> OpenForSubjectAsync(string moduleCode, string subjectType, long subjectId, CancellationToken cancellationToken = default) =>
        store.OpenForSubjectAsync(moduleCode, subjectType, subjectId, cancellationToken);

    public Task<IReadOnlyList<Approval>> PendingForRoleAsync(string roleCode, CancellationToken cancellationToken = default) =>
        store.PendingForRoleAsync(roleCode, cancellationToken);

    public Task<IReadOnlyList<ApprovalEvent>> TrailAsync(long approvalId, CancellationToken cancellationToken = default) =>
        store.TrailAsync(approvalId, cancellationToken);

    /// <summary>A Kyiv day of one role's decisions; the column is UTC, so the day is handed over as two instants.</summary>
    public Task<ApprovalTally> TallyForRoleAsync(string roleCode, DateOnly day, CancellationToken cancellationToken = default) =>
        store.TallyForRoleAsync(
            roleCode,
            Localization.Formats.FromKyiv(day, TimeOnly.MinValue),
            Localization.Formats.FromKyiv(day.AddDays(1), TimeOnly.MinValue),
            cancellationToken);

    /// <summary>
    /// Whether this person may take this decision, and whether the decision is one the platform will write down.
    /// <see langword="null"/> when there is nothing to refuse.
    /// </summary>
    private Result<Approval>? Refuse(Approval approval, ApprovalDecision decision, long actorUserId)
    {
        if (!approval.IsOpen)
        {
            return AlreadyDecidedBy(approval);
        }

        if (!ItemVerdicts.IsKnown(decision.Verdict) || (decision.Items ?? []).Any(static item => !ItemVerdicts.IsKnown(item.Verdict)))
        {
            return Fail(ApprovalErrors.VerdictUnknown, "A verdict is approve, reject or change.");
        }

        // The rule that makes this mechanism bearable to be on the receiving end of.
        if (!decision.HasItsReasons)
        {
            return Fail(ApprovalErrors.CommentRequired, "Refusing or changing somebody's work needs a reason.");
        }

        if (!MayDecide(approval, actorUserId))
        {
            return Fail(ApprovalErrors.NotYours, $"User {actorUserId.ToString(CultureInfo.InvariantCulture)} is not who this approval was assigned to.");
        }

        return null;
    }

    /// <summary>
    /// Assigned to a person: that person. Assigned to a role: anybody active who holds it — checked against the
    /// directory now, not against the role somebody held when the card was drawn.
    /// </summary>
    private bool MayDecide(Approval approval, long actorUserId)
    {
        if (users.FindById(actorUserId) is not { } actor || !actor.CanWork)
        {
            return false;
        }

        return approval.AssignedUserId is { } assignee
            ? assignee == actorUserId
            : actor.HasRole(approval.AssignedRole);
    }

    /// <summary>The answer a second press gets: not an error to be sorry about, but the name of who was first.</summary>
    private async Task<Result<Approval>> AlreadyDecidedAsync(long approvalId, CancellationToken cancellationToken) =>
        await store.FindAsync(approvalId, cancellationToken) is { } current
            ? AlreadyDecidedBy(current)
            : Fail(ApprovalErrors.NotFound, $"There is no approval {approvalId.ToString(CultureInfo.InvariantCulture)}.");

    private Result<Approval> AlreadyDecidedBy(Approval approval)
    {
        string who = approval.DecidedBy is { } id && users.FindById(id) is { } person ? person.FullName : string.Empty;
        return Fail(ApprovalErrors.AlreadyDecided, who.Length > 0 ? who : approval.Status);
    }

    private static string Details(Dictionary<string, string> values) => JsonSerializer.Serialize(values, Json);

    private static Result<Approval> Fail(string code, string detail) =>
        Result.Fail<Approval>(new AppError(code, ErrorLevel.Error, detail));

    [LoggerMessage(Level = LogLevel.Information, Message = "Approval {Kind} (#{ApprovalId}) requested from {Role}")]
    private static partial void LogRequested(ILogger logger, string kind, long approvalId, string role);

    [LoggerMessage(Level = LogLevel.Information, Message = "Approval {Kind} (#{ApprovalId}) is {Status}, decided by user {ActorUserId}")]
    private static partial void LogDecided(ILogger logger, string kind, long approvalId, string status, long actorUserId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Approval {Kind} #{ApprovalId} not decided: the module refused it — {Why}")]
    private static partial void LogRefusedByModule(ILogger logger, string kind, long approvalId, string why);

    [LoggerMessage(Level = LogLevel.Information, Message = "Approval {Kind} (#{ApprovalId}) was cancelled by its requester")]
    private static partial void LogCancelled(ILogger logger, string kind, long approvalId);
}
