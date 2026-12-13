using StockFlow.Domain.Calculations;

namespace StockFlow.UnitTests.Domain;

public class AverageCostCalculatorTests
{
    [Fact]
    public void AT01_receipt_blends_into_weighted_average()
    {
        // 10 on hand at 5.00; receipt of 10 at 7.00 → average 6.00.
        Assert.Equal(6.0000m, AverageCostCalculator.AfterInbound(10m, 5.00m, 10m, 7.00m));
    }

    [Fact]
    public void Result_is_rounded_to_4_decimals_half_away_from_zero()
    {
        // (3×1 + 1×2) / 4 = 1.25 ; (2×1 + 1×2)/3 = 1.33333.. → 1.3333
        Assert.Equal(1.3333m, AverageCostCalculator.AfterInbound(2m, 1m, 1m, 2m));
        // (1×0.00005 + 1×0.0001)/2 = 0.000075 → 0.0001
        Assert.Equal(0.0001m, AverageCostCalculator.AfterInbound(1m, 0.00005m, 1m, 0.0001m));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void BR_COST_04_nothing_on_hand_takes_posting_unit_cost(decimal onHand) =>
        Assert.Equal(7.25m, AverageCostCalculator.AfterInbound(onHand, 5.00m, 4m, 7.25m));

    [Fact]
    public void Inbound_quantity_must_be_positive() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => AverageCostCalculator.AfterInbound(1m, 1m, 0m, 1m));

    [Fact]
    public void BR_COST_05_reversal_removes_the_receipt_from_the_average()
    {
        // Undo AT-01: 20 on hand at 6.00, reverse 10 at 7.00 → 5.00.
        Assert.Equal(5.0000m, AverageCostCalculator.AfterInboundReversal(20m, 6.00m, 10m, 7.00m));
    }

    [Fact]
    public void BR_COST_05_reversal_leaving_no_stock_keeps_average()
    {
        Assert.Equal(6.00m, AverageCostCalculator.AfterInboundReversal(10m, 6.00m, 10m, 7.00m));
        Assert.Equal(6.00m, AverageCostCalculator.AfterInboundReversal(5m, 6.00m, 10m, 7.00m));
    }

    [Fact]
    public void BR_COST_05_reversal_with_non_positive_result_keeps_average()
    {
        // (12×1 − 10×5) / 2 < 0 → unchanged.
        Assert.Equal(1.00m, AverageCostCalculator.AfterInboundReversal(12m, 1.00m, 10m, 5.00m));
    }
}
