namespace StockFlow.Domain.Calculations;

/// <summary>A purchase or sales order line whose amounts are computed by <see cref="TotalsCalculator"/>.</summary>
public interface IPricedLine
{
    decimal QuantityOrdered { get; }
    decimal UnitPrice { get; }
    decimal DiscountPercent { get; }
    decimal TaxRatePercent { get; }
    decimal GrossAmount { get; set; }
    decimal DiscountAmount { get; set; }
    decimal TaxAmount { get; set; }
    decimal LineTotal { get; set; }
}

public static class PricedLineExtensions
{
    /// <summary>Recomputes and stores the line's rounded amounts; returns them.</summary>
    public static LineAmounts ApplyAmounts(this IPricedLine line)
    {
        var a = TotalsCalculator.Line(line.QuantityOrdered, line.UnitPrice, line.DiscountPercent, line.TaxRatePercent);
        line.GrossAmount = a.GrossAmount;
        line.DiscountAmount = a.DiscountAmount;
        line.TaxAmount = a.TaxAmount;
        line.LineTotal = a.LineTotal;
        return a;
    }
}
