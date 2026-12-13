using StockFlow.Application.Common;
using StockFlow.Application.Inventory;
using StockFlow.Application.Inventory.Posting;
using StockFlow.Domain.Enums;
using StockFlow.Web.Inventory;

namespace StockFlow.UnitTests.Inventory;

/// <summary>Pure posting/inventory rules (no database).</summary>
public class PostingRulesTests
{
    private static PostingRequest Request(PostingSourceType source, params PostingLine[] lines) =>
        new() { SourceType = source, SourceId = 1, IdempotencyKey = Guid.NewGuid(), Lines = lines };

    private static PostingLine Line(TransactionType type, decimal qty, decimal? cost = null, bool updatesAvg = false, bool consumes = false) =>
        new() { SourceLineId = 1, ProductId = 1, WarehouseId = 1, TransactionType = type, Quantity = qty, UnitCost = cost, UpdatesAverageCost = updatesAvg, ConsumesReservation = consumes };

    private static IReadOnlyList<string?> Fields(Action action) => Assert.Throws<AppException>(action).Errors.Select(e => e.Field).ToList();

    [Theory]
    [InlineData(PostingSourceType.GoodsReceipt, TransactionType.PurchaseReceipt, true)]
    [InlineData(PostingSourceType.GoodsReceipt, TransactionType.AdjustmentIncrease, false)]
    [InlineData(PostingSourceType.SalesDispatch, TransactionType.SalesDispatch, true)]
    [InlineData(PostingSourceType.StockAdjustment, TransactionType.OpeningStock, true)]
    [InlineData(PostingSourceType.StockAdjustment, TransactionType.AdjustmentDecrease, true)]
    [InlineData(PostingSourceType.StockAdjustment, TransactionType.TransferOut, false)]
    [InlineData(PostingSourceType.TransferDispatch, TransactionType.TransferOut, true)]
    [InlineData(PostingSourceType.TransferDispatch, TransactionType.TransferIn, false)]
    [InlineData(PostingSourceType.TransferReceipt, TransactionType.TransferIn, true)]
    public void BR_INV_01_each_document_posts_only_its_own_transaction_types(PostingSourceType source, TransactionType type, bool allowed) =>
        Assert.Equal(allowed, PostingValidation.IsAllowed(source, type));

    [Fact]
    public void Valid_receipt_line_passes() =>
        PostingValidation.ValidatePost(Request(PostingSourceType.GoodsReceipt, Line(TransactionType.PurchaseReceipt, 5, 2m, updatesAvg: true)));

    [Fact]
    public void BR_INV_02_quantity_sign_must_match_direction() =>
        Assert.Equal(["lines[0].quantity"], Fields(() => PostingValidation.ValidatePost(Request(PostingSourceType.SalesDispatch, Line(TransactionType.SalesDispatch, 5)))));

    [Fact]
    public void Zero_quantity_and_more_than_4_decimals_are_rejected()
    {
        Assert.Contains("lines[0].quantity", Fields(() => PostingValidation.ValidatePost(Request(PostingSourceType.StockAdjustment, Line(TransactionType.AdjustmentIncrease, 0)))));
        Assert.Contains("lines[0].quantity", Fields(() => PostingValidation.ValidatePost(Request(PostingSourceType.StockAdjustment, Line(TransactionType.AdjustmentIncrease, 1.00001m)))));
    }

    [Fact]
    public void BR_COST_01_average_cost_update_needs_inbound_quantity_and_cost() =>
        Assert.Contains("lines[0].unitCost", Fields(() => PostingValidation.ValidatePost(Request(PostingSourceType.GoodsReceipt, Line(TransactionType.PurchaseReceipt, 5, null, updatesAvg: true)))));

    [Fact]
    public void Only_sales_dispatch_lines_consume_a_reservation() =>
        Assert.Contains("lines[0].consumesReservation", Fields(() => PostingValidation.ValidatePost(Request(PostingSourceType.StockAdjustment, Line(TransactionType.AdjustmentDecrease, -1, consumes: true)))));

    [Fact]
    public void Header_and_lines_are_required() =>
        Assert.Contains("lines", Fields(() => PostingValidation.ValidatePost(new PostingRequest { SourceType = PostingSourceType.GoodsReceipt, SourceId = 1, IdempotencyKey = Guid.NewGuid(), Lines = [] })));

    [Fact]
    public void Reservations_need_positive_quantities() =>
        Assert.Equal(["lines[0].quantity", "lines[1].warehouseId"],
            Fields(() => PostingValidation.ValidateReservations([new ReservationLine(1, 1, 0), new ReservationLine(1, 0, 2)])));

    [Theory]
    [InlineData(100, 30, true, 70)]
    [InlineData(100, 100, false, 0)]
    [InlineData(0, -5, false, 0)]
    [InlineData(10, -2, true, 12)]
    public void BR_INV_10_low_stock_is_available_below_minimum(decimal minimum, decimal available, bool low, decimal shortfall)
    {
        Assert.Equal(low, StockRules.IsLowStock(minimum, available));
        Assert.Equal(shortfall, StockRules.Shortfall(minimum, available));
    }

    [Fact]
    public void M4_08_nightly_run_is_scheduled_for_the_next_run_time_in_business_time()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("UTC+3", TimeSpan.FromHours(3), "UTC+3", "UTC+3");
        // 20:00 UTC = 23:00 local -> next 02:00 local = 23:00 UTC same day = 3 h.
        Assert.Equal(TimeSpan.FromHours(3), ReconciliationBackgroundService.NextDelay(new DateTime(2026, 12, 14, 20, 0, 0, DateTimeKind.Utc), zone, new TimeOnly(2, 0)));
        // 00:00 UTC = 03:00 local -> next 02:00 local tomorrow = 23 h.
        Assert.Equal(TimeSpan.FromHours(23), ReconciliationBackgroundService.NextDelay(new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc), zone, new TimeOnly(2, 0)));
    }
}
