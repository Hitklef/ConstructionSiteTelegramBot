using IBK.Bots.Materials.Domain;

namespace IBK.Bots.Materials.Application.Abstractions;

/// <summary>Where a dictionary entry came from (DB_SCHEMA §4 <c>match_dictionary.source</c>).</summary>
public static class DictionarySources
{
    /// <summary>The office answered a question about this wording.</summary>
    public const string OfficeAnswer = "office_answer";

    /// <summary>Somebody entered it by hand.</summary>
    public const string Manual = "manual";

    /// <summary>It came out of a substitution both sides confirmed.</summary>
    public const string Substitution = "substitution";

    public static bool IsKnown(string? source) => source is OfficeAnswer or Manual or Substitution;
}

/// <summary>One thing this supplier's wording has meant here before.</summary>
/// <param name="Id">Its id.</param>
/// <param name="DocTextNormalized">The document's wording, in comparison form.</param>
/// <param name="SupplierNormalized">Whose wording; null means any supplier's.</param>
/// <param name="ObjectId">Where; null means every site.</param>
/// <param name="ResourceItemPosNo">The sheet position it means.</param>
/// <param name="TargetName">What that position is called, for the note on the card.</param>
/// <param name="Source">Who taught it.</param>
public sealed record DictionaryEntry(
    long Id,
    string DocTextNormalized,
    string? SupplierNormalized,
    long? ObjectId,
    string ResourceItemPosNo,
    string TargetName,
    string Source);

/// <summary>An analogue both the foreman and the office agreed to (DB_SCHEMA §4 <c>substitutions</c>).</summary>
/// <param name="Id">Its id.</param>
/// <param name="ObjectId">Where it applies; null means everywhere.</param>
/// <param name="SupplierNormalized">Whose; null means anybody's.</param>
/// <param name="OrderedResourceItemId">The position that was ordered.</param>
/// <param name="OrderedNameNormalized">What was ordered, in comparison form.</param>
/// <param name="DeliveredNameNormalized">What arrived instead, in comparison form.</param>
/// <param name="IsConfirmed">Both sides have said yes.</param>
/// <param name="TimesUsed">How often it has matched something since.</param>
public sealed record Substitution(
    long Id,
    long? ObjectId,
    string? SupplierNormalized,
    long? OrderedResourceItemId,
    string OrderedNameNormalized,
    string DeliveredNameNormalized,
    bool IsConfirmed,
    int TimesUsed);

/// <summary>
/// What this bot has learned about how suppliers write things (plan/16 §4). It is the difference between a module
/// that asks the same question every month and one that asks it once: the office's answer and a confirmed analogue
/// both become entries, and the next document with that wording matches itself.
/// </summary>
public interface IMatchingMemory
{
    /// <summary>Everything that could apply to this object, most specific first.</summary>
    Task<IReadOnlyList<DictionaryEntry>> DictionaryAsync(long objectId, CancellationToken cancellationToken = default);

    /// <summary>Remembers what a wording means; the same wording twice updates rather than duplicates.</summary>
    Task<DictionaryEntry> RememberAsync(
        string docTextNormalized,
        string? supplierNormalized,
        long? objectId,
        string resourceItemPosNo,
        string targetName,
        string source,
        CancellationToken cancellationToken = default);

    /// <summary>The analogues that could apply to this object.</summary>
    Task<IReadOnlyList<Substitution>> SubstitutionsAsync(long objectId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records an analogue. It becomes usable only once both sides have confirmed it — the foreman says what
    /// arrived and the office says it is acceptable, and neither of them alone decides that.
    /// </summary>
    Task<Substitution> RecordSubstitutionAsync(
        long? objectId,
        string? supplierNormalized,
        long? orderedResourceItemId,
        string orderedNameNormalized,
        string deliveredNameNormalized,
        long? confirmedByForeman,
        long? confirmedByOffice,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    /// <summary>One more document matched by it.</summary>
    Task UsedAsync(long substitutionId, CancellationToken cancellationToken = default);

    /// <summary>Records a question for the office and returns its id.</summary>
    Task<long> AskAsync(
        long deliveryItemId,
        long objectId,
        string kind,
        string question,
        IReadOnlyList<MatchCandidate> options,
        DateTimeOffset at,
        CancellationToken cancellationToken = default);

    /// <summary>Closes a question with what was decided.</summary>
    Task ResolveAsync(long deliveryItemId, string answer, long actorUserId, DateTimeOffset at, CancellationToken cancellationToken = default);
}
