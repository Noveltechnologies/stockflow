using StockFlow.Domain.Enums;

namespace StockFlow.Application.Adjustments;

/// <summary>
/// Pure computation rules of adjustments (contract "Computation rules the service owns"; BR-ADJ-02/03/05/06).
/// Shared by preview, detail, list and posting so the numbers always agree.
/// </summary>
public static class AdjustmentRules
{
    public const string DecreaseHint =
        "This adjustment needs approval because it decreases stock, so an Inventory Manager must approve it before it posts. Quantities are checked again at posting.";
    public const string NoApprovalHint = "No approval needed. Submitting posts this adjustment immediately.";
    public const string OpeningStockHint = "No approval needed. Opening stock posts as soon as it is submitted.";

    public static string ThresholdHint(decimal increaseValue, decimal threshold) =>
        $"This adjustment needs approval because its increase value ({StockDocHelpers.Money(increaseValue)}) is above the approval threshold of {StockDocHelpers.Money(threshold)}, so an Inventory Manager must approve it before it posts.";

    /// <summary>Reason codes in display order (Opening Stock last, only with Inventory.OpeningStock).</summary>
    public static readonly IReadOnlyList<AdjustmentReason> ReasonOrder =
    [
        AdjustmentReason.CountCorrection, AdjustmentReason.Damaged, AdjustmentReason.Expired, AdjustmentReason.LostOrStolen,
        AdjustmentReason.Found, AdjustmentReason.CustomerReturn, AdjustmentReason.SupplierReturn, AdjustmentReason.Other,
        AdjustmentReason.OpeningStock,
    ];

    /// <summary>A product "has an average" once its moving average is above zero (never received → 0, BR-ADJ-05).</summary>
    public static decimal? Average(decimal averageCost) => averageCost > 0 ? averageCost : null;

    /// <summary>Unit cost must be entered: no average yet, or Opening Stock (BR-ADJ-05/06).</summary>
    public static bool UnitCostRequired(AdjustmentReason reason, decimal? average) => average is null || reason == AdjustmentReason.OpeningStock;

    public sealed record LineEvaluation(decimal? Change, decimal? Cost, bool CostRequired, decimal? Value);

    /// <summary>Resulting change (counted − base on hand, or the entered change), cost and value of an unposted line.</summary>
    public static LineEvaluation Evaluate(AdjustmentReason reason, AdjustmentLineMode mode, decimal? counted, decimal? change,
        decimal? enteredCost, decimal? average, decimal onHandBase)
    {
        decimal? resulting = mode == AdjustmentLineMode.Counted
            ? counted is { } c ? c - onHandBase : null
            : change;
        var costRequired = UnitCostRequired(reason, average);
        var cost = costRequired ? enteredCost : average;
        decimal? value = resulting is { } r && cost is { } k ? StockDocHelpers.Round2(r * k) : null;
        return new LineEvaluation(resulting, cost, costRequired, value);
    }

    /// <summary>Σ rounded values of increase lines and of decrease lines (lines without a value are skipped).</summary>
    public static (decimal Increase, decimal Decrease) Totals(IEnumerable<(decimal? Change, decimal? Value)> lines)
    {
        decimal increase = 0, decrease = 0;
        foreach (var (change, value) in lines)
        {
            if (change is not { } c || value is not { } v) continue;
            if (c > 0) increase += v;
            else decrease += v;
        }
        return (increase, decrease);
    }

    /// <summary>BR-ADJ-03 / BR-ADJ-06: whether approval is needed, and the sentence to show.</summary>
    public static (bool Requires, string Hint) Approval(AdjustmentReason reason, IEnumerable<decimal?> changes, decimal increaseValue, decimal threshold)
    {
        if (reason == AdjustmentReason.OpeningStock) return (false, OpeningStockHint);
        if (changes.Any(c => c < 0)) return (true, DecreaseHint);
        if (increaseValue > threshold) return (true, ThresholdHint(increaseValue, threshold));
        return (false, NoApprovalHint);
    }
}
