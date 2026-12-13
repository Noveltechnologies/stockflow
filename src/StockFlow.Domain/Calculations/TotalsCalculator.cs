namespace StockFlow.Domain.Calculations;

/// <summary>Amounts of one order line, each rounded to 2 decimals (BR-GEN-08).</summary>
public readonly record struct LineAmounts(decimal GrossAmount, decimal DiscountAmount, decimal NetAmount, decimal TaxAmount, decimal LineTotal);

/// <summary>Header totals = sums of rounded line amounts (BR-GEN-08). SubTotal = Σ Gross.</summary>
public readonly record struct DocumentTotals(decimal SubTotal, decimal DiscountTotal, decimal TaxTotal, decimal GrandTotal);

/// <summary>
/// Purchase and sales line/total arithmetic (01-business-rules "Totals"): Gross = round(Qty × UnitPrice);
/// Discount = round(Gross × Disc%); Net = Gross − Discount; Tax = round(Net × Tax%); LineTotal = Net + Tax.
/// Rounding is half away from zero to 2 decimals. Pure: used by services and for the UI's live preview.
/// </summary>
public static class TotalsCalculator
{
    public static decimal RoundAmount(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    public static decimal RoundPrice(decimal value) => Math.Round(value, 4, MidpointRounding.AwayFromZero);

    public static LineAmounts Line(decimal quantity, decimal unitPrice, decimal discountPercent, decimal taxRatePercent)
    {
        var gross = RoundAmount(quantity * unitPrice);
        var discount = RoundAmount(gross * discountPercent / 100m);
        var net = gross - discount;
        var tax = RoundAmount(net * taxRatePercent / 100m);
        return new LineAmounts(gross, discount, net, tax, net + tax);
    }

    public static DocumentTotals Totals(IEnumerable<LineAmounts> lines)
    {
        decimal sub = 0, disc = 0, tax = 0, grand = 0;
        foreach (var l in lines)
        {
            sub += l.GrossAmount;
            disc += l.DiscountAmount;
            tax += l.TaxAmount;
            grand += l.LineTotal;
        }
        return new DocumentTotals(sub, disc, tax, grand);
    }

    /// <summary>Net unit price before tax: unit price × (1 − discount %), 4 decimals (BR-COST-03).</summary>
    public static decimal NetUnitPrice(decimal unitPrice, decimal discountPercent) =>
        RoundPrice(unitPrice * (1m - discountPercent / 100m));
}
