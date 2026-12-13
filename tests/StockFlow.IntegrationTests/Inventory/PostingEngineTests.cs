using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Common;
using StockFlow.Application.Idempotency;
using StockFlow.Application.Inventory.Posting;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Inventory;
using StockFlow.IntegrationTests.Infrastructure;

namespace StockFlow.IntegrationTests.Inventory;

/// <summary>Posting engine on real SQL Server: BR-INV, BR-COST and acceptance scenarios AT-01..AT-12 at engine level.</summary>
[Collection(InventoryCollection.Name)]
public class PostingEngineTests(StockFlowWebFactory factory)
{
    private readonly StockTestData _data = new(factory);

    [Fact]
    public async Task AT_01_receipt_updates_moving_average_and_writes_one_ledger_row()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        await _data.OpeningStockAsync(productId, main, 10, 5.00m);
        var (_, receipt) = await _data.CreatePurchaseReceiptAsync(main, productId, ordered: 10, received: 10, unitPrice: 7.00m);

        var result = await _data.PostAsync(new PostingRequest
        {
            SourceType = PostingSourceType.GoodsReceipt, SourceId = receipt.GoodsReceiptId, IdempotencyKey = Guid.NewGuid(), DocumentNumber = receipt.GrnNumber,
            Lines = [new PostingLine { SourceLineId = receipt.Items[0].GoodsReceiptItemId, ProductId = productId, WarehouseId = main,
                TransactionType = TransactionType.PurchaseReceipt, Quantity = 10, UnitCost = 7.00m, UpdatesAverageCost = true }],
        });

        var balance = await _data.BalanceAsync(productId, main);
        var product = await _data.ProductAsync(productId);
        var receiptRows = (await _data.LedgerAsync(productId)).Where(t => t.SourceType == PostingSourceType.GoodsReceipt).ToList();
        Assert.Equal(20m, balance!.QuantityOnHand);
        Assert.Equal(6.00m, product.AverageCost);
        Assert.True(product.HasTransactions);
        var row = Assert.Single(receiptRows);
        Assert.Equal(10m, row.Quantity);
        Assert.Equal(7.00m, row.UnitCost);
        Assert.Equal(20m, row.BalanceAfter);
        Assert.Equal(row.StockTransactionId, balance.LastTransactionId);
        Assert.Equal(row.StockTransactionId, result.Lines.Single().StockTransactionId);
        Assert.Equal(result.PostedAt, row.TransactionDate);
    }

    [Fact]
    public async Task BR_COST_01_average_is_company_wide_across_warehouses()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var north = await _data.WarehouseIdAsync("NORTH");
        var productId = await _data.CreateProductAsync();
        await _data.OpeningStockAsync(productId, main, 30, 4m);
        await _data.OpeningStockAsync(productId, north, 10, 8m); // Q = 30 at 4 → (30·4 + 10·8) / 40 = 5

        Assert.Equal(5m, (await _data.ProductAsync(productId)).AverageCost);
    }

    [Fact]
    public async Task BR_COST_02_outbound_lines_record_the_current_average_and_do_not_change_it()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        await _data.OpeningStockAsync(productId, main, 10, 2.5m);

        var result = await _data.AdjustAsync(productId, main, -4);
        var increase = await _data.AdjustAsync(productId, main, 1);

        Assert.Equal(2.5m, result.Lines.Single().UnitCost);
        Assert.Equal(6m, result.Lines.Single().BalanceAfter);
        Assert.Equal(2.5m, increase.Lines.Single().UnitCost);
        Assert.Equal(2.5m, (await _data.ProductAsync(productId)).AverageCost);
    }

    [Fact]
    public async Task BR_COST_04_inbound_with_nothing_on_hand_sets_average_to_unit_cost()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync(averageCost: 9m); // stale average from earlier stock, now 0 on hand
        await _data.OpeningStockAsync(productId, main, 5, 3.3333m);

        Assert.Equal(3.3333m, (await _data.ProductAsync(productId)).AverageCost);
    }

    [Fact]
    public async Task BR_COST_05_receipt_reversal_removes_its_cost_from_the_average()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        await _data.OpeningStockAsync(productId, main, 10, 5m);
        var (_, receipt) = await _data.CreatePurchaseReceiptAsync(main, productId, 10, 10, 7m);
        await _data.PostAsync(ReceiptRequest(receipt, productId, main, 10, 7m));
        Assert.Equal(6m, (await _data.ProductAsync(productId)).AverageCost);

        var reversal = await _data.WithEngineAsync(e => e.ReverseAsync(new ReversalRequest
        {
            SourceType = PostingSourceType.GoodsReceipt, SourceId = receipt.GoodsReceiptId, IdempotencyKey = Guid.NewGuid(),
        }));

        Assert.Equal(5m, (await _data.ProductAsync(productId)).AverageCost); // (20·6 − 10·7) / 10
        Assert.Equal(10m, (await _data.BalanceAsync(productId, main))!.QuantityOnHand);
        var line = reversal.Lines.Single();
        Assert.Equal(-10m, line.Quantity);
        Assert.Equal(7m, line.UnitCost);
        Assert.Equal(TransactionType.PurchaseReceipt, line.TransactionType);
        Assert.True(reversal.IsReversal);
        Assert.NotNull(reversal.ReversesPostingId);
    }

    [Fact]
    public async Task BR_COST_05_reversal_leaving_no_stock_keeps_the_average()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        var (_, receipt) = await _data.CreatePurchaseReceiptAsync(main, productId, 10, 10, 7m);
        await _data.PostAsync(ReceiptRequest(receipt, productId, main, 10, 7m));

        await _data.WithEngineAsync(e => e.ReverseAsync(new ReversalRequest
        {
            SourceType = PostingSourceType.GoodsReceipt, SourceId = receipt.GoodsReceiptId, IdempotencyKey = Guid.NewGuid(),
        }));

        Assert.Equal(7m, (await _data.ProductAsync(productId)).AverageCost);
        Assert.Equal(0m, (await _data.BalanceAsync(productId, main))!.QuantityOnHand);
    }

    [Fact]
    public async Task AT_02_dispatch_consumes_reservation_at_engine_level()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        await _data.OpeningStockAsync(productId, main, 20, 3m);
        var (so, dispatch) = await _data.CreateSalesDispatchAsync(main, productId, ordered: 8, dispatch: 5);
        await _data.WithEngineAsync(e => e.ReserveAsync([new ReservationLine(productId, main, 8, so.Items[0].SalesOrderItemId)]));

        var result = await _data.PostAsync(DispatchRequest(dispatch, productId, main, 5));

        var balance = await _data.BalanceAsync(productId, main);
        Assert.Equal(15m, balance!.QuantityOnHand);
        Assert.Equal(3m, balance.QuantityReserved);
        Assert.Equal(3m, result.Lines.Single().UnitCost); // COGS at average, BR-SAL-10
    }

    [Fact]
    public async Task BR_INV_04_dispatch_may_use_its_own_reservation_but_not_more_than_reserved()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        await _data.OpeningStockAsync(productId, main, 5, 1m);
        var (so, dispatch) = await _data.CreateSalesDispatchAsync(main, productId, ordered: 5, dispatch: 5);
        await _data.WithEngineAsync(e => e.ReserveAsync([new ReservationLine(productId, main, 5)]));

        // Available is 0, yet the dispatch consuming its own reservation is allowed.
        var adjustment = await _data.CreateAdjustmentAsync(main, AdjustmentReason.Damaged, productId);
        var ex = await Assert.ThrowsAsync<AppException>(() => _data.PostAsync(StockTestData.AdjustmentRequest(adjustment, productId, main, -1)));
        Assert.Equal(ErrorCodes.InsufficientStock, ex.Code);

        await _data.PostAsync(DispatchRequest(dispatch, productId, main, 5));
        var balance = await _data.BalanceAsync(productId, main);
        Assert.Equal(0m, balance!.QuantityOnHand);
        Assert.Equal(0m, balance.QuantityReserved);

        // A dispatch beyond the reservation fails even with stock on hand.
        await _data.OpeningStockAsync(productId, main, 10, 1m);
        var (_, second) = await _data.CreateSalesDispatchAsync(main, productId, ordered: 3, dispatch: 3);
        var tooMuch = await Assert.ThrowsAsync<AppException>(() => _data.PostAsync(DispatchRequest(second, productId, main, 3)));
        Assert.Equal(ErrorCodes.InsufficientStock, tooMuch.Code);
        var line = Assert.IsAssignableFrom<IReadOnlyList<InsufficientStockLine>>(tooMuch.Details).Single();
        Assert.Equal(0m, line.Available);
        Assert.Equal(3m, line.Requested);
        Assert.Equal(second.Items[0].SalesDispatchItemId, line.LineId);
        _ = so;
    }

    [Fact]
    public async Task BR_INV_04_decrease_cannot_make_stock_negative_or_eat_reserved_stock()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        await _data.OpeningStockAsync(productId, main, 10, 1m);
        await _data.WithEngineAsync(e => e.ReserveAsync([new ReservationLine(productId, main, 4)]));

        var adjustment = await _data.CreateAdjustmentAsync(main, AdjustmentReason.Damaged, productId);
        var ex = await Assert.ThrowsAsync<AppException>(() => _data.PostAsync(StockTestData.AdjustmentRequest(adjustment, productId, main, -7)));

        Assert.Equal(ErrorCodes.InsufficientStock, ex.Code);
        Assert.Equal(422, ex.StatusCode);
        var line = Assert.IsAssignableFrom<IReadOnlyList<InsufficientStockLine>>(ex.Details).Single();
        Assert.Equal(6m, line.Available);
        Assert.Equal(7m, line.Requested);
        Assert.Contains("6 available, 7 needed", ex.Message);
        var balance = await _data.BalanceAsync(productId, main);
        Assert.Equal(10m, balance!.QuantityOnHand);
        Assert.Null(await _data.QueryAsync(db => db.StockPostings.FirstOrDefaultAsync(p => p.SourceType == PostingSourceType.StockAdjustment && p.SourceId == adjustment.StockAdjustmentId)));

        await _data.PostAsync(StockTestData.AdjustmentRequest(adjustment, productId, main, -6));
        Assert.Equal(4m, (await _data.BalanceAsync(productId, main))!.QuantityOnHand);
    }

    [Fact]
    public async Task BR_INV_04_insufficient_stock_names_every_short_line_and_nothing_changes()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var products = await _data.CreateProductsAsync(3);
        await _data.OpeningStockAsync(products[0], main, 10, 1m);
        await _data.OpeningStockAsync(products[1], main, 1, 1m);
        var adjustment = await _data.CreateAdjustmentAsync(main, AdjustmentReason.Damaged, products.ToArray());

        var ex = await Assert.ThrowsAsync<AppException>(() => _data.PostAsync(new PostingRequest
        {
            SourceType = PostingSourceType.StockAdjustment, SourceId = adjustment.StockAdjustmentId, IdempotencyKey = Guid.NewGuid(),
            Lines = products.Select((p, i) => new PostingLine { SourceLineId = adjustment.Items[i].StockAdjustmentItemId, ProductId = p, WarehouseId = main,
                TransactionType = TransactionType.AdjustmentDecrease, Quantity = -2 }).ToList(),
        }));

        var shortLines = Assert.IsAssignableFrom<IReadOnlyList<InsufficientStockLine>>(ex.Details);
        Assert.Equal([products[1], products[2]], shortLines.Select(l => l.ProductId).Order().ToArray());
        Assert.Equal(10m, (await _data.BalanceAsync(products[0], main))!.QuantityOnHand); // rolled back
    }

    [Fact]
    public async Task AT_03_reserve_is_all_or_nothing_and_lists_short_lines()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var products = await _data.CreateProductsAsync(2);
        await _data.OpeningStockAsync(products[0], main, 4, 1m);
        await _data.OpeningStockAsync(products[1], main, 4, 1m);

        var ex = await Assert.ThrowsAsync<AppException>(() => _data.WithEngineAsync(e => e.ReserveAsync(
        [
            new ReservationLine(products[0], main, 3, SourceLineId: 101),
            new ReservationLine(products[1], main, 6, SourceLineId: 102),
        ])));

        Assert.Equal(ErrorCodes.InsufficientStock, ex.Code);
        var line = Assert.IsAssignableFrom<IReadOnlyList<InsufficientStockLine>>(ex.Details).Single();
        Assert.Equal(102, line.LineId);
        Assert.Equal(products[1], line.ProductId);
        Assert.Equal(4m, line.Available);
        Assert.Equal(6m, line.Requested);
        Assert.StartsWith("T-", line.Sku);
        Assert.Equal("Main Warehouse", line.WarehouseName);
        Assert.Equal(0m, (await _data.BalanceAsync(products[0], main))!.QuantityReserved); // nothing reserved
        Assert.Equal(0m, (await _data.BalanceAsync(products[1], main))!.QuantityReserved);
    }

    [Fact]
    public async Task BR_SAL_07_release_returns_reserved_stock_and_never_goes_below_zero()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        await _data.OpeningStockAsync(productId, main, 10, 1m);
        await _data.WithEngineAsync(e => e.ReserveAsync([new ReservationLine(productId, main, 6)]));

        await _data.WithEngineAsync(e => e.ReleaseAsync([new ReservationLine(productId, main, 4)]));
        Assert.Equal(2m, (await _data.BalanceAsync(productId, main))!.QuantityReserved);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _data.WithEngineAsync(e => e.ReleaseAsync([new ReservationLine(productId, main, 3)])));
        Assert.Equal(2m, (await _data.BalanceAsync(productId, main))!.QuantityReserved);
        Assert.Single(await _data.LedgerAsync(productId)); // reservations never touch the ledger
    }

    [Fact]
    public async Task AT_04_two_parallel_decreases_of_available_stock_exactly_one_succeeds()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        await _data.OpeningStockAsync(productId, main, 5, 1m);
        var adjustments = new[]
        {
            await _data.CreateAdjustmentAsync(main, AdjustmentReason.Damaged, productId),
            await _data.CreateAdjustmentAsync(main, AdjustmentReason.Damaged, productId),
        };

        var outcomes = await Task.WhenAll(adjustments.Select(async a =>
        {
            try
            {
                await _data.PostAsync(StockTestData.AdjustmentRequest(a, productId, main, -5)); // own DI scope + connection
                return "ok";
            }
            catch (AppException ex) { return ex.Code; }
        }));

        Assert.Equal(1, outcomes.Count(o => o == "ok"));
        Assert.Equal(1, outcomes.Count(o => o == ErrorCodes.InsufficientStock));
        Assert.Equal(0m, (await _data.BalanceAsync(productId, main))!.QuantityOnHand);
    }

    [Fact]
    public async Task Quality_five_parallel_dispatches_of_the_same_product_no_deadlock_no_negative_stock()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        await _data.OpeningStockAsync(productId, main, 12, 2m);
        var dispatches = new List<Domain.Sales.SalesDispatch>();
        for (var i = 0; i < 5; i++)
        {
            var (_, d) = await _data.CreateSalesDispatchAsync(main, productId, 3, 3);
            dispatches.Add(d);
        }
        await _data.WithEngineAsync(e => e.ReserveAsync([new ReservationLine(productId, main, 12)])); // 4 orders' worth of reservation

        var outcomes = await Task.WhenAll(dispatches.Select(async d =>
        {
            try
            {
                await using var scope = await factory.ScopeForAsync(Users.Warehouse);
                var uow = scope.ServiceProvider.GetRequiredService<IPostingUnitOfWork>();
                var engine = scope.ServiceProvider.GetRequiredService<IPostingService>();
                var key = Guid.NewGuid();
                await uow.RunAsync(key, "test/dispatch", IdempotencyService.ComputeHash(new { d.SalesDispatchId }),
                    ct => engine.PostAsync(DispatchRequest(d, productId, main, 3, key), ct));
                return "ok";
            }
            catch (AppException ex) { return ex.Code; }
        }));

        Assert.Equal(4, outcomes.Count(o => o == "ok"));
        Assert.Equal(1, outcomes.Count(o => o == ErrorCodes.InsufficientStock));
        Assert.DoesNotContain(ErrorCodes.Unavailable, outcomes);
        var balance = await _data.BalanceAsync(productId, main);
        Assert.Equal(0m, balance!.QuantityOnHand);
        Assert.Equal(0m, balance.QuantityReserved);
        var ledger = await _data.LedgerAsync(productId);
        Assert.Equal(balance.QuantityOnHand, ledger.Sum(t => t.Quantity));
        Assert.Equal([9m, 6m, 3m, 0m], ledger.Skip(1).Select(t => t.BalanceAfter).ToArray()); // strictly serialized
    }

    [Fact]
    public async Task AT_05_same_key_twice_posts_once_and_returns_identical_result()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        await _data.OpeningStockAsync(productId, main, 10, 1m);
        var adjustment = await _data.CreateAdjustmentAsync(main, AdjustmentReason.Damaged, productId);
        var key = Guid.NewGuid();
        var hash = IdempotencyService.ComputeHash(new { adjustment.StockAdjustmentId, change = -3 });

        async Task<PostingResult> Run()
        {
            await using var scope = await factory.ScopeForAsync(Users.Inventory);
            var uow = scope.ServiceProvider.GetRequiredService<IPostingUnitOfWork>();
            var engine = scope.ServiceProvider.GetRequiredService<IPostingService>();
            return await uow.RunAsync(key, "stock-adjustments/approve", hash,
                ct => engine.PostAsync(StockTestData.AdjustmentRequest(adjustment, productId, main, -3, key), ct));
        }

        var first = await Run();
        var second = await Run();
        var direct = await _data.PostAsync(StockTestData.AdjustmentRequest(adjustment, productId, main, -3, key)); // engine-level replay

        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(first), System.Text.Json.JsonSerializer.Serialize(second));
        Assert.Equal(first.StockPostingId, direct.StockPostingId);
        Assert.Equal(first.Lines, direct.Lines);
        Assert.Equal(7m, (await _data.BalanceAsync(productId, main))!.QuantityOnHand);
        Assert.Single(await _data.QueryAsync(db => db.StockPostings.Where(p => p.IdempotencyKey == key).ToListAsync()));
        Assert.Equal(2, (await _data.LedgerAsync(productId)).Count);

        var mismatch = await Assert.ThrowsAsync<AppException>(async () =>
        {
            await using var scope = await factory.ScopeForAsync(Users.Inventory);
            await scope.ServiceProvider.GetRequiredService<IPostingUnitOfWork>().RunAsync(key, "stock-adjustments/approve",
                IdempotencyService.ComputeHash(new { adjustment.StockAdjustmentId, change = -4 }), _ => Task.FromResult(1));
        });
        Assert.Equal(ErrorCodes.IdempotencyMismatch, mismatch.Code);
    }

    [Fact]
    public async Task AT_05_concurrent_requests_with_the_same_key_post_once()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        await _data.OpeningStockAsync(productId, main, 10, 1m);
        var adjustment = await _data.CreateAdjustmentAsync(main, AdjustmentReason.Damaged, productId);
        var key = Guid.NewGuid();
        var hash = IdempotencyService.ComputeHash(new { adjustment.StockAdjustmentId });

        var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
        {
            await using var scope = await factory.ScopeForAsync(Users.Inventory);
            var uow = scope.ServiceProvider.GetRequiredService<IPostingUnitOfWork>();
            var engine = scope.ServiceProvider.GetRequiredService<IPostingService>();
            return await uow.RunAsync(key, "stock-adjustments/approve", hash,
                ct => engine.PostAsync(StockTestData.AdjustmentRequest(adjustment, productId, main, -3, key), ct));
        }));

        Assert.Single(results.Select(r => r.StockPostingId).Distinct());
        Assert.Equal(7m, (await _data.BalanceAsync(productId, main))!.QuantityOnHand);
    }

    [Fact]
    public async Task AT_06_document_posted_again_with_a_new_key_is_already_posted()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        var (_, receipt) = await _data.CreatePurchaseReceiptAsync(main, productId, 10, 10, 2m);
        await _data.PostAsync(ReceiptRequest(receipt, productId, main, 10, 2m));

        var ex = await Assert.ThrowsAsync<AppException>(() => _data.PostAsync(ReceiptRequest(receipt, productId, main, 10, 2m)));

        Assert.Equal(ErrorCodes.AlreadyPosted, ex.Code);
        Assert.Equal(409, ex.StatusCode);
        Assert.Equal(10m, (await _data.BalanceAsync(productId, main))!.QuantityOnHand);
        Assert.Single(await _data.LedgerAsync(productId));
    }

    [Fact]
    public async Task AT_07_fault_after_ledger_insert_rolls_back_everything()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        var (po, receipt) = await _data.CreatePurchaseReceiptAsync(main, productId, 10, 10, 4m);
        var auditBefore = await _data.QueryAsync(db => db.AuditLogs.CountAsync(a => a.EntityType == nameof(StockPosting)));

        await using (var scope = await factory.ScopeForAsync(Users.Inventory))
        {
            var engine = ActivatorUtilities.CreateInstance<PostingService>(scope.ServiceProvider,
                new object[] { new IPostingFaultInjector[] { new ThrowingInjector() } });
            var uow = scope.ServiceProvider.GetRequiredService<IPostingUnitOfWork>();
            var db = factory.Db(scope);
            var key = Guid.NewGuid();
            await Assert.ThrowsAsync<InjectedFault>(() => uow.RunAsync(key, "goods-receipts/post", "h", async ct =>
            {
                // As a document service would: change the document, then post, in one unit of work.
                var doc = await db.GoodsReceipts.SingleAsync(g => g.GoodsReceiptId == receipt.GoodsReceiptId, ct);
                doc.MarkPosted(Guid.NewGuid(), DateTime.UtcNow);
                return await engine.PostAsync(ReceiptRequest(receipt, productId, main, 10, 4m, key), ct);
            }));
        }

        Assert.Empty(await _data.LedgerAsync(productId));
        Assert.Null(await _data.BalanceAsync(productId, main));
        var product = await _data.ProductAsync(productId);
        Assert.Equal(0m, product.AverageCost);
        Assert.False(product.HasTransactions);
        Assert.Equal(PostedDocumentStatus.Draft, await _data.QueryAsync(db => db.GoodsReceipts.Where(g => g.GoodsReceiptId == receipt.GoodsReceiptId).Select(g => g.Status).SingleAsync()));
        Assert.False(await _data.QueryAsync(db => db.StockPostings.AnyAsync(p => p.SourceType == PostingSourceType.GoodsReceipt && p.SourceId == receipt.GoodsReceiptId)));
        Assert.Equal(auditBefore, await _data.QueryAsync(db => db.AuditLogs.CountAsync(a => a.EntityType == nameof(StockPosting))));
        _ = po;
    }

    [Fact]
    public async Task AT_09_BR_INV_05_inactive_product_or_warehouse_at_posting_time_is_rejected()
    {
        var warehouseId = await _data.CreateWarehouseAsync();
        var productId = await _data.CreateProductAsync();
        await _data.OpeningStockAsync(productId, warehouseId, 5, 1m);

        await _data.QueryAsync(db => db.Products.Where(p => p.ProductId == productId).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, false)));
        var adjustment = await _data.CreateAdjustmentAsync(warehouseId, AdjustmentReason.Damaged, productId);
        var inactiveProduct = await Assert.ThrowsAsync<AppException>(() => _data.PostAsync(StockTestData.AdjustmentRequest(adjustment, productId, warehouseId, -1)));
        Assert.Equal(ErrorCodes.InactiveReference, inactiveProduct.Code);

        await _data.QueryAsync(db => db.Products.Where(p => p.ProductId == productId).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsActive, true)));
        await _data.QueryAsync(db => db.Warehouses.Where(w => w.WarehouseId == warehouseId).ExecuteUpdateAsync(s => s.SetProperty(w => w.IsActive, false)));
        var inactiveWarehouse = await Assert.ThrowsAsync<AppException>(() => _data.PostAsync(StockTestData.AdjustmentRequest(adjustment, productId, warehouseId, -1)));
        Assert.Equal(ErrorCodes.InactiveReference, inactiveWarehouse.Code);
        Assert.Equal(5m, (await _data.BalanceAsync(productId, warehouseId))!.QuantityOnHand);
    }

    [Fact]
    public async Task BR_INV_06_reversal_offsets_exactly_once_and_references_originals()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        await _data.OpeningStockAsync(productId, main, 10, 2m);
        var adjustment = await _data.CreateAdjustmentAsync(main, AdjustmentReason.Damaged, productId);
        var original = await _data.PostAsync(StockTestData.AdjustmentRequest(adjustment, productId, main, -4));

        var reversal = await _data.WithEngineAsync(e => e.ReverseAsync(new ReversalRequest
        {
            SourceType = PostingSourceType.StockAdjustment, SourceId = adjustment.StockAdjustmentId, IdempotencyKey = Guid.NewGuid(),
        }));

        var row = reversal.Lines.Single();
        Assert.Equal(original.Lines[0].StockTransactionId, row.ReversesTransactionId);
        Assert.Equal(4m, row.Quantity);
        Assert.Equal(TransactionType.AdjustmentDecrease, row.TransactionType);
        Assert.Equal(original.Lines[0].UnitCost, row.UnitCost);
        Assert.Equal(original.StockPostingId, reversal.ReversesPostingId);
        Assert.Equal(10m, (await _data.BalanceAsync(productId, main))!.QuantityOnHand);

        var twice = await Assert.ThrowsAsync<AppException>(() => _data.WithEngineAsync(e => e.ReverseAsync(new ReversalRequest
        {
            SourceType = PostingSourceType.StockAdjustment, SourceId = adjustment.StockAdjustmentId, IdempotencyKey = Guid.NewGuid(),
        })));
        Assert.Equal(ErrorCodes.AlreadyPosted, twice.Code);

        var notPosted = await _data.CreateAdjustmentAsync(main, AdjustmentReason.Damaged, productId);
        var none = await Assert.ThrowsAsync<AppException>(() => _data.WithEngineAsync(e => e.ReverseAsync(new ReversalRequest
        {
            SourceType = PostingSourceType.StockAdjustment, SourceId = notPosted.StockAdjustmentId, IdempotencyKey = Guid.NewGuid(),
        })));
        Assert.Equal(ErrorCodes.InvalidTransition, none.Code);
    }

    [Fact]
    public async Task BR_SAL_09_dispatch_reversal_returns_stock_and_reservation()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        await _data.OpeningStockAsync(productId, main, 10, 3m);
        var (_, dispatch) = await _data.CreateSalesDispatchAsync(main, productId, 6, 6);
        await _data.WithEngineAsync(e => e.ReserveAsync([new ReservationLine(productId, main, 6)]));
        await _data.PostAsync(DispatchRequest(dispatch, productId, main, 6));

        await _data.WithEngineAsync(e => e.ReverseAsync(new ReversalRequest
        {
            SourceType = PostingSourceType.SalesDispatch, SourceId = dispatch.SalesDispatchId, IdempotencyKey = Guid.NewGuid(), RestoreReservations = true,
        }));

        var balance = await _data.BalanceAsync(productId, main);
        Assert.Equal(10m, balance!.QuantityOnHand);
        Assert.Equal(6m, balance.QuantityReserved);
        Assert.Equal(3m, (await _data.ProductAsync(productId)).AverageCost);
    }

    [Fact]
    public async Task AT_12_receipt_reversal_blocked_when_stock_already_dispatched()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        var (_, receipt) = await _data.CreatePurchaseReceiptAsync(main, productId, 10, 10, 5m);
        await _data.PostAsync(ReceiptRequest(receipt, productId, main, 10, 5m));
        await _data.AdjustAsync(productId, main, -8);

        var ex = await Assert.ThrowsAsync<AppException>(() => _data.WithEngineAsync(e => e.ReverseAsync(new ReversalRequest
        {
            SourceType = PostingSourceType.GoodsReceipt, SourceId = receipt.GoodsReceiptId, IdempotencyKey = Guid.NewGuid(),
        })));

        Assert.Equal(ErrorCodes.InsufficientStock, ex.Code);
        Assert.Equal(2m, (await _data.BalanceAsync(productId, main))!.QuantityOnHand);
        Assert.False(await _data.QueryAsync(db => db.StockPostings.AnyAsync(p => p.SourceType == PostingSourceType.GoodsReceipt && p.SourceId == receipt.GoodsReceiptId && p.IsReversal)));
    }

    [Fact]
    public async Task BR_INV_07_balance_row_created_on_first_posting_concurrently_without_duplicates()
    {
        var warehouseId = await _data.CreateWarehouseAsync();
        var productId = await _data.CreateProductAsync();
        Assert.Null(await _data.BalanceAsync(productId, warehouseId));
        var adjustments = new List<StockAdjustment>();
        for (var i = 0; i < 4; i++) adjustments.Add(await _data.CreateAdjustmentAsync(warehouseId, AdjustmentReason.Found, productId));

        await Task.WhenAll(adjustments.Select(a => _data.PostAsync(StockTestData.AdjustmentRequest(a, productId, warehouseId, 2))));

        var balance = await _data.BalanceAsync(productId, warehouseId);
        Assert.Equal(8m, balance!.QuantityOnHand);
        Assert.Equal(1, await _data.QueryAsync(db => db.InventoryBalances.CountAsync(b => b.ProductId == productId)));
    }

    [Fact]
    public async Task BR_INV_08_balance_equals_ledger_sum_and_balance_after_is_running_total()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        await _data.OpeningStockAsync(productId, main, 10.5m, 1m);
        await _data.AdjustAsync(productId, main, -0.1234m);
        await _data.AdjustAsync(productId, main, 3.0001m);

        var ledger = await _data.LedgerAsync(productId);
        var balance = await _data.BalanceAsync(productId, main);
        Assert.Equal(13.3767m, balance!.QuantityOnHand);
        Assert.Equal(balance.QuantityOnHand, ledger.Sum(t => t.Quantity));
        var running = 0m;
        foreach (var row in ledger) { running += row.Quantity; Assert.Equal(running, row.BalanceAfter); }
    }

    [Fact]
    public async Task Posting_writes_an_audit_entry_in_the_same_transaction()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        var result = await _data.OpeningStockAsync(productId, main, 1, 1m);

        var entry = await _data.QueryAsync(db => db.AuditLogs.SingleAsync(a => a.EntityType == nameof(StockPosting) && a.EntityId == result.StockPostingId.ToString()));
        Assert.Equal("Post", entry.Action);
    }

    [Fact]
    public async Task Malformed_lines_are_rejected_with_validation_failed()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        var adjustment = await _data.CreateAdjustmentAsync(main, AdjustmentReason.Found, productId);

        var ex = await Assert.ThrowsAsync<AppException>(() => _data.PostAsync(new PostingRequest
        {
            SourceType = PostingSourceType.StockAdjustment, SourceId = adjustment.StockAdjustmentId, IdempotencyKey = Guid.NewGuid(),
            Lines = [new PostingLine { SourceLineId = 1, ProductId = productId, WarehouseId = main, TransactionType = TransactionType.PurchaseReceipt, Quantity = -1 }],
        }));

        Assert.Equal(ErrorCodes.ValidationFailed, ex.Code);
    }

    [Fact]
    public async Task Lock_balances_requires_a_transaction_and_returns_snapshots()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        await _data.OpeningStockAsync(productId, main, 7, 1m);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _data.WithEngineAsync(e => e.LockBalancesAsync([new StockKey(productId, main)])));

        await using var scope = await factory.ScopeForAsync(Users.Inventory);
        var uow = scope.ServiceProvider.GetRequiredService<IPostingUnitOfWork>();
        var engine = scope.ServiceProvider.GetRequiredService<IPostingService>();
        var snapshot = await uow.RunAsync(Guid.NewGuid(), "test/lock", "h", async ct =>
            (await engine.LockBalancesAsync([new StockKey(productId, main), new StockKey(productId, main + 100000)], ct)).Values.ToList());
        Assert.Equal([7m, 0m], snapshot.OrderByDescending(s => s.OnHand).Select(s => s.OnHand).ToArray());
    }

    [Fact]
    public async Task Database_check_constraints_are_the_backstop_against_negative_or_over_reserved_stock()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        await _data.OpeningStockAsync(productId, main, 3, 1m);

        var negative = await Assert.ThrowsAnyAsync<SqlException>(() => _data.QueryAsync(db =>
            db.Database.ExecuteSqlAsync($"UPDATE [inventory].[InventoryBalance] SET [QuantityOnHand] = -1, [QuantityReserved] = 0 WHERE [ProductId] = {productId}")));
        var overReserved = await Assert.ThrowsAnyAsync<SqlException>(() => _data.QueryAsync(db =>
            db.Database.ExecuteSqlAsync($"UPDATE [inventory].[InventoryBalance] SET [QuantityReserved] = 4 WHERE [ProductId] = {productId}")));

        Assert.Equal(547, negative.Number);
        Assert.Equal(547, overReserved.Number);
    }

    // ------------------------------------------------------------- helpers

    internal static PostingRequest ReceiptRequest(Domain.Purchasing.GoodsReceipt receipt, int productId, int warehouseId, decimal quantity, decimal unitCost, Guid? key = null) => new()
    {
        SourceType = PostingSourceType.GoodsReceipt, SourceId = receipt.GoodsReceiptId, IdempotencyKey = key ?? Guid.NewGuid(), DocumentNumber = receipt.GrnNumber,
        Lines = [new PostingLine { SourceLineId = receipt.Items[0].GoodsReceiptItemId, ProductId = productId, WarehouseId = warehouseId,
            TransactionType = TransactionType.PurchaseReceipt, Quantity = quantity, UnitCost = unitCost, UpdatesAverageCost = true }],
    };

    internal static PostingRequest DispatchRequest(Domain.Sales.SalesDispatch dispatch, int productId, int warehouseId, decimal quantity, Guid? key = null) => new()
    {
        SourceType = PostingSourceType.SalesDispatch, SourceId = dispatch.SalesDispatchId, IdempotencyKey = key ?? Guid.NewGuid(), DocumentNumber = dispatch.DispatchNumber,
        Lines = [new PostingLine { SourceLineId = dispatch.Items[0].SalesDispatchItemId, ProductId = productId, WarehouseId = warehouseId,
            TransactionType = TransactionType.SalesDispatch, Quantity = -quantity, ConsumesReservation = true }],
    };

    private sealed class InjectedFault : Exception;

    private sealed class ThrowingInjector : IPostingFaultInjector
    {
        public Task AfterLedgerInsertAsync(long stockPostingId, CancellationToken cancellationToken) => throw new InjectedFault();
    }
}
