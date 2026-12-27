namespace IBK.Bots.Expenses.Application.Prepared;

/// <summary>The numbers from <c>core.settings</c> that decide whether a result is doubtful (plan/05 §4, plan/13 §4).</summary>
/// <param name="AutoWriteConfidence"><c>expenses.auto_write_confidence</c> — below it, the person confirms.</param>
/// <param name="ConfirmationMargin"><c>expenses.confirmation_margin</c> — this much above the threshold is still doubtful.</param>
/// <param name="ConfirmAboveAmountKop"><c>expenses.confirm_above_amount_kop</c> — a total above it is always confirmed.</param>
/// <param name="TotalMismatchPercent"><c>expenses.total_mismatch_percent</c> — how far the items may be from the printed total.</param>
public sealed record DoubtThresholds(
    double AutoWriteConfidence,
    double ConfirmationMargin,
    long ConfirmAboveAmountKop,
    double TotalMismatchPercent)
{
    /// <summary>The catalogue defaults of plan/05 §4, for code that has no settings at hand.</summary>
    public static DoubtThresholds Defaults { get; } = new(0.80, 0.05, 5_000_000, 1);
}

/// <summary>
/// Why a prepared submission is shown as a card even when the admin switched the confirmation off (plan/13 §4):
/// the model was not sure, the items do not add up to the receipt, the amount is large, or the same thing seems to
/// have been written already. Each reason is a warning line the person reads on the card. Pure: the settings come
/// in as numbers, the duplicate check comes in as a fact.
/// </summary>
public static class SubmissionDoubts
{
    public static IReadOnlyList<string> Evaluate(PreparedSubmission prepared, DoubtThresholds thresholds, bool looksLikeDuplicate)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        ArgumentNullException.ThrowIfNull(thresholds);

        List<string> warnings = [];
        if (prepared.Confidence < thresholds.AutoWriteConfidence + Math.Max(0, thresholds.ConfirmationMargin))
        {
            warnings.Add(PreparedWarnings.LowConfidence);
        }

        if (IsMismatch(prepared, thresholds.TotalMismatchPercent))
        {
            warnings.Add(PreparedWarnings.TotalMismatch);
        }

        if (thresholds.ConfirmAboveAmountKop > 0 && prepared.TotalKop > thresholds.ConfirmAboveAmountKop)
        {
            warnings.Add(PreparedWarnings.LargeAmount);
        }

        if (looksLikeDuplicate)
        {
            warnings.Add(PreparedWarnings.PossibleDuplicate);
        }

        return warnings;
    }

    /// <summary>
    /// Whether the items add up to the printed total within the tolerance. A mismatch usually means OCR misread a
    /// digit, the model skipped or doubled a line, or a discount was applied — all worth a human look (MTB TASK-009).
    /// Unknown totals (plain text) and empty item lists are not mismatches.
    /// </summary>
    public static bool IsMismatch(PreparedSubmission prepared, double tolerancePercent)
    {
        ArgumentNullException.ThrowIfNull(prepared);

        if (prepared.ReceiptTotalKop is not { } total || total <= 0 || prepared.TotalKop <= 0)
        {
            return false;
        }

        double deviation = Math.Abs(prepared.TotalKop - total) / (double)total * 100d;
        return deviation > Math.Max(0, tolerancePercent);
    }
}
