using IBK.Bots.Core.Abstractions;
using IBK.Bots.Core.Abstractions.Approvals;
using IBK.Bots.Core.Abstractions.Conversation;
using IBK.Bots.Core.Abstractions.MasterData;
using IBK.Bots.Core.Abstractions.Modules;
using Npgsql;

namespace IBK.Bots.Testing;

/// <summary>
/// An approval handler the test writes: it renders a card it can recognise again, and its <c>ApplyAsync</c> writes a
/// row on Core's own connection — which is the only way a test can prove that the module's half and Core's half are
/// one transaction (A06).
/// </summary>
public sealed class TestApprovalHandler(
    string kind = TestApprovalHandler.DefaultKind,
    string moduleCode = ModuleCodes.Expenses,
    IFlow? correction = null,
    Func<ApprovalContext, Task>? onApply = null,
    string? requesterMessage = null) : IApprovalHandler
{
    public const string DefaultKind = ApprovalKinds.InvoiceReview;

    /// <summary>Its card's first line; a test looks for this to know the right card was drawn.</summary>
    public const string CardTitle = "Накладна";

    /// <summary>Everything that was applied, in order — the module's side of the story.</summary>
    public List<ApprovalDecision> Applied { get; } = [];

    /// <summary>Who saw a card, so a test can count the fan-out without reading Telegram.</summary>
    public List<long> Rendered { get; } = [];

    public string Kind => kind;

    public string ModuleCode => moduleCode;

    public Task<Screen> RenderCardAsync(Approval approval, UserInfo viewer, string language, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(approval);
        ArgumentNullException.ThrowIfNull(viewer);

        lock (Rendered)
        {
            Rendered.Add(viewer.Id);
        }

        return Task.FromResult(new Screen(
            CardTitle,
            $"{approval.SubjectType} #{approval.SubjectId.ToString(System.Globalization.CultureInfo.InvariantCulture)}"));
    }

    public async Task ApplyAsync(ApprovalContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        lock (Applied)
        {
            Applied.Add(context.Decision);
        }

        if (onApply is not null)
        {
            await onApply(context);
        }
    }

    public IFlow? CorrectionFlow(Approval approval) => correction;

    /// <summary>What the requester is told in the kind's own words; null for Core's, empty for nothing at all.</summary>
    public Task<string?> RequesterMessageAsync(Approval approval, UserInfo requester, string language, CancellationToken cancellationToken) =>
        Task.FromResult(requesterMessage);

    /// <summary>
    /// A handler whose <c>ApplyAsync</c> writes into <c>core.counters</c> on Core's own connection and then throws.
    /// It is how A06 is proved: if the two halves were not one transaction, the counter would survive the failure.
    /// </summary>
    public static TestApprovalHandler ThatWritesThenFails(string counterKey, string kind = DefaultKind) =>
        new(kind, onApply: async context =>
        {
            await using NpgsqlCommand command = new(
                "INSERT INTO core.counters (key, value, created_at) VALUES (@key, 1, now()) " +
                "ON CONFLICT (key) DO UPDATE SET value = core.counters.value + 1",
                (NpgsqlConnection)context.Connection,
                (NpgsqlTransaction)context.Transaction);
            command.Parameters.AddWithValue("key", counterKey);
            await command.ExecuteNonQueryAsync(CancellationToken.None);

            throw new InvalidOperationException("the module failed after writing");
        });

    /// <summary>A handler that only writes, so a test can see the write committed with the decision.</summary>
    public static TestApprovalHandler ThatWrites(string counterKey, string kind = DefaultKind) =>
        new(kind, onApply: async context =>
        {
            await using NpgsqlCommand command = new(
                "INSERT INTO core.counters (key, value, created_at) VALUES (@key, 1, now()) " +
                "ON CONFLICT (key) DO UPDATE SET value = core.counters.value + 1",
                (NpgsqlConnection)context.Connection,
                (NpgsqlTransaction)context.Transaction);
            command.Parameters.AddWithValue("key", counterKey);
            await command.ExecuteNonQueryAsync(CancellationToken.None);
        });
}
