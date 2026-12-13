using StockFlow.Domain.Calculations;
using StockFlow.Domain.Purchasing;

namespace StockFlow.UnitTests.Domain;

public class TotalsCalculatorTests
{
    [Fact]
    public void AT16_line_amounts_round_half_away_from_zero_at_each_step()
    {
        var line = TotalsCalculator.Line(quantity: 3m, unitPrice: 3.3333m, discountPercent: 10m, taxRatePercent: 15m);

        Assert.Equal(10.00m, line.GrossAmount);
        Assert.Equal(1.00m, line.DiscountAmount);
        Assert.Equal(9.00m, line.NetAmount);
        Assert.Equal(1.35m, line.TaxAmount);
        Assert.Equal(10.35m, line.LineTotal);
    }

    [Theory]
    [InlineData(0.005, 0.01)]
    [InlineData(0.015, 0.02)]
    [InlineData(0.025, 0.03)] // banker's rounding would give 0.02
    [InlineData(-0.025, -0.03)]
    [InlineData(2.675, 2.68)]
    public void RoundAmount_is_half_away_from_zero(decimal value, decimal expected) =>
        Assert.Equal(expected, TotalsCalculator.RoundAmount(value));

    [Fact]
    public void Header_totals_are_sums_of_rounded_lines()
    {
        var lines = new[]
        {
            TotalsCalculator.Line(3m, 3.3333m, 10m, 15m),
            TotalsCalculator.Line(1m, 0.005m, 0m, 0m),
            TotalsCalculator.Line(2m, 12.50m, 0m, 10m),
        };

        var totals = TotalsCalculator.Totals(lines);

        Assert.Equal(10.00m + 0.01m + 25.00m, totals.SubTotal);
        Assert.Equal(1.00m, totals.DiscountTotal);
        Assert.Equal(1.35m + 0m + 2.50m, totals.TaxTotal);
        Assert.Equal(10.35m + 0.01m + 27.50m, totals.GrandTotal);
        Assert.Equal(totals.SubTotal - totals.DiscountTotal + totals.TaxTotal, totals.GrandTotal);
    }

    [Fact]
    public void Net_unit_price_is_price_less_discount_to_4_decimals()
    {
        Assert.Equal(3.0000m, TotalsCalculator.NetUnitPrice(3.3333m, 10m)); // 2.99997 → 3.0000
        Assert.Equal(11.2500m, TotalsCalculator.NetUnitPrice(12.50m, 10m));
        Assert.Equal(1.2346m, TotalsCalculator.NetUnitPrice(1.23456m, 0m));
    }

    [Fact]
    public void Purchase_order_recalculates_line_and_header_amounts()
    {
        var po = new PurchaseOrder();
        po.Items.Add(new PurchaseOrderItem { QuantityOrdered = 3m, UnitPrice = 3.3333m, DiscountPercent = 10m, TaxRatePercent = 15m });

        var totals = po.RecalculateTotals();

        Assert.Equal(10.35m, po.Items[0].LineTotal);
        Assert.Equal(10.35m, po.GrandTotal);
        Assert.Equal(totals.GrandTotal, po.GrandTotal);
    }
}
