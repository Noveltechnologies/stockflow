namespace StockFlow.Domain.Calculations;

/// <summary>
/// Moving weighted average cost per product, company-wide (BR-COST-01..05). A_new = (Q·A + q·c) / (Q + q) where
/// Q = total on hand across all warehouses before the posting and A = old average. Stored with 4 decimals.
/// </summary>
public static class AverageCostCalculator
{
    public static decimal Round(decimal value) => Math.Round(value, 4, MidpointRounding.AwayFromZero);

    /// <summary>Inbound cost posting (purchase receipt, opening stock, first-cost adjustment).</summary>
    /// <param name="totalOnHandBefore">Q: on hand across all warehouses before the posting.</param>
    /// <param name="currentAverage">A: current average cost.</param>
    /// <param name="quantity">q: quantity received (&gt; 0).</param>
    /// <param name="unitCost">c: unit cost of the posting.</param>
    public static decimal AfterInbound(decimal totalOnHandBefore, decimal currentAverage, decimal quantity, decimal unitCost)
    {
        if (quantity <= 0) throw new ArgumentOutOfRangeException(nameof(quantity), "Inbound quantity must be positive.");
        // BR-COST-04: nothing on hand before → the new average is this posting's unit cost.
        if (totalOnHandBefore <= 0) return Round(unitCost);
        return Round((totalOnHandBefore * currentAverage + quantity * unitCost) / (totalOnHandBefore + quantity));
    }

    /// <summary>
    /// Reversal of an inbound posting (BR-COST-05): removes its quantity and cost from the average. If no stock
    /// remains, or the result is ≤ 0, the average stays unchanged.
    /// </summary>
    public static decimal AfterInboundReversal(decimal totalOnHandBefore, decimal currentAverage, decimal quantity, decimal unitCost)
    {
        if (quantity <= 0) throw new ArgumentOutOfRangeException(nameof(quantity), "Reversed quantity must be positive.");
        var remaining = totalOnHandBefore - quantity;
        if (remaining <= 0) return currentAverage;
        var result = (totalOnHandBefore * currentAverage - quantity * unitCost) / remaining;
        return result <= 0 ? currentAverage : Round(result);
    }
}
