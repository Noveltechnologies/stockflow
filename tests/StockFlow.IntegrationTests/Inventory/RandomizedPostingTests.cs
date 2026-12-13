using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Common;
using StockFlow.Application.Inventory;
using StockFlow.Application.Inventory.Posting;
using StockFlow.Domain.Enums;
using StockFlow.IntegrationTests.Infrastructure;
using Xunit.Abstractions;

namespace StockFlow.IntegrationTests.Inventory;

/// <summary>
/// AT-13: many random valid postings, reversals and reservations across 3 warehouses and 10 products; afterwards
/// every balance equals its ledger sum, reserved equals the open reservations created, and R12 shows no difference.
/// Count: env STOCKFLOW_AT13_COUNT (default 2,000); seed: STOCKFLOW_AT13_SEED (default random, printed).
/// </summary>
[Collection(InventoryCollection.Name)]
public class RandomizedPostingTests(StockFlowWebFactory factory, ITestOutputHelper output)
{
    private readonly StockTestData _data = new(factory);

    [Fact]
    public async Task AT_13_random_postings_and_reversals_keep_balances_equal_to_the_ledger()
    {
        var count = int.TryParse(Environment.GetEnvironmentVariable("STOCKFLOW_AT13_COUNT"), out var c) && c > 0 ? c : 2000;
        var seed = int.TryParse(Environment.GetEnvironmentVariable("STOCKFLOW_AT13_SEED"), out var s) ? s : Random.Shared.Next();
        output.WriteLine($"AT-13: {count} operations, seed {seed}");
        var random = new Random(seed);

        var warehouses = new[] { await _data.CreateWarehouseAsync(), await _data.CreateWarehouseAsync(), await _data.CreateWarehouseAsync() };
        var products = await _data.CreateProductsAsync(10);
        var adjustmentIds = new Queue<int>(await _data.CreateAdjustmentIdsAsync(warehouses[0], count));
        var nextDispatchId = new Queue<int>(await CreateDispatchIdsAsync(warehouses[0], products[0], count / 4 + 1));
        var transferIds = new Queue<int>(await CreateTransferIdsAsync(warehouses[0], warehouses[1], products[0], count / 4 + 1));

        var model = new Dictionary<StockKey, (decimal OnHand, decimal Reserved)>();
        (decimal OnHand, decimal Reserved) Get(StockKey k) => model.GetValueOrDefault(k);
        void Add(StockKey k, decimal onHand, decimal reserved) { var v = Get(k); model[k] = (v.OnHand + onHand, v.Reserved + reserved); }
        var reversible = new List<(PostingSourceType Type, int SourceId, List<PostingLineResult> Lines)>();

        var stopwatch = Stopwatch.StartNew();
        await using var scope = await factory.ScopeForAsync(Users.Inventory);
        var engine = scope.ServiceProvider.GetRequiredService<IPostingService>();
        var db = factory.Db(scope);
        var ops = new Dictionary<string, int>();

        for (var n = 0; n < count; n++)
        {
            var key = new StockKey(products[random.Next(products.Count)], warehouses[random.Next(warehouses.Length)]);
            var (onHand, reserved) = Get(key);
            var available = onHand - reserved;
            var roll = random.Next(100);
            string op;

            if (roll < 20 || onHand == 0)
            {
                op = "inbound-cost";
                var q = Qty(random, 1, 50);
                var r = await engine.PostAsync(Adjustment(adjustmentIds.Dequeue(), key, TransactionType.OpeningStock, q, Math.Round((decimal)random.NextDouble() * 20 + 0.5m, 4), true));
                Add(key, q, 0);
                reversible.Add((PostingSourceType.StockAdjustment, r.SourceId, r.Lines.ToList()));
            }
            else if (roll < 30)
            {
                op = "increase-at-average";
                var q = Qty(random, 1, 10);
                var r = await engine.PostAsync(Adjustment(adjustmentIds.Dequeue(), key, TransactionType.AdjustmentIncrease, q, null, false));
                Add(key, q, 0);
                reversible.Add((PostingSourceType.StockAdjustment, r.SourceId, r.Lines.ToList()));
            }
            else if (roll < 45 && available > 0)
            {
                op = "decrease";
                var q = Math.Min(available, Qty(random, 1, 20));
                var r = await engine.PostAsync(Adjustment(adjustmentIds.Dequeue(), key, TransactionType.AdjustmentDecrease, -q, null, false));
                Add(key, -q, 0);
                reversible.Add((PostingSourceType.StockAdjustment, r.SourceId, r.Lines.ToList()));
            }
            else if (roll < 60 && available > 0)
            {
                op = "reserve";
                var q = Math.Min(available, Qty(random, 1, 15));
                await engine.ReserveAsync([new ReservationLine(key.ProductId, key.WarehouseId, q)]);
                Add(key, 0, q);
            }
            else if (roll < 65 && reserved > 0)
            {
                op = "release";
                var q = Math.Min(reserved, Qty(random, 1, 10));
                await engine.ReleaseAsync([new ReservationLine(key.ProductId, key.WarehouseId, q)]);
                Add(key, 0, -q);
            }
            else if (roll < 80 && reserved > 0 && nextDispatchId.Count > 0)
            {
                op = "dispatch";
                var q = Math.Min(reserved, Qty(random, 1, 10));
                var r = await engine.PostAsync(new PostingRequest
                {
                    SourceType = PostingSourceType.SalesDispatch, SourceId = nextDispatchId.Dequeue(), IdempotencyKey = Guid.NewGuid(),
                    Lines = [new PostingLine { SourceLineId = 1, ProductId = key.ProductId, WarehouseId = key.WarehouseId,
                        TransactionType = TransactionType.SalesDispatch, Quantity = -q, ConsumesReservation = true }],
                });
                Add(key, -q, -q);
                reversible.Add((PostingSourceType.SalesDispatch, r.SourceId, r.Lines.ToList()));
            }
            else if (roll < 90 && available > 0 && transferIds.Count > 0)
            {
                op = "transfer";
                var destination = new StockKey(key.ProductId, warehouses.Where(w => w != key.WarehouseId).ElementAt(random.Next(2)));
                var q = Math.Min(available, Qty(random, 1, 10));
                var transferId = transferIds.Dequeue();
                var outbound = await engine.PostAsync(new PostingRequest
                {
                    SourceType = PostingSourceType.TransferDispatch, SourceId = transferId, IdempotencyKey = Guid.NewGuid(),
                    Lines = [new PostingLine { SourceLineId = 1, ProductId = key.ProductId, WarehouseId = key.WarehouseId, TransactionType = TransactionType.TransferOut, Quantity = -q }],
                });
                Add(key, -q, 0);
                await engine.PostAsync(new PostingRequest
                {
                    SourceType = PostingSourceType.TransferReceipt, SourceId = transferId, IdempotencyKey = Guid.NewGuid(),
                    Lines = [new PostingLine { SourceLineId = 1, ProductId = destination.ProductId, WarehouseId = destination.WarehouseId,
                        TransactionType = TransactionType.TransferIn, Quantity = q, UnitCost = outbound.Lines[0].UnitCost }],
                });
                Add(destination, q, 0);
            }
            else if (reversible.Count > 0)
            {
                op = "reversal";
                var index = random.Next(reversible.Count);
                var candidate = reversible[index];
                var line = candidate.Lines.Single();
                var k = new StockKey(line.ProductId, line.WarehouseId);
                var restore = candidate.Type == PostingSourceType.SalesDispatch;
                var (h, rsv) = Get(k);
                // Reversing an inbound row is a decrease: needs available ≥ q (BR-INV-04); otherwise it must fail.
                var valid = line.Quantity < 0 || h - rsv >= line.Quantity;
                try
                {
                    await engine.ReverseAsync(new ReversalRequest
                    {
                        SourceType = candidate.Type, SourceId = candidate.SourceId, IdempotencyKey = Guid.NewGuid(), RestoreReservations = restore,
                    });
                    Assert.True(valid, $"Reversal of {candidate.Type} {candidate.SourceId} should have failed (op {n})");
                    Add(k, -line.Quantity, restore ? -line.Quantity : 0);
                    reversible.RemoveAt(index);
                }
                catch (AppException ex) when (ex.Code == "insufficient_stock")
                {
                    Assert.False(valid, $"Reversal of {candidate.Type} {candidate.SourceId} failed unexpectedly (op {n})");
                    op = "reversal-blocked";
                }
            }
            else
            {
                op = "skip";
            }
            ops[op] = ops.GetValueOrDefault(op) + 1;
            db.ChangeTracker.Clear();
        }
        stopwatch.Stop();
        output.WriteLine($"AT-13 ran in {stopwatch.Elapsed.TotalSeconds:0.0} s: {string.Join(", ", ops.OrderBy(o => o.Key).Select(o => $"{o.Key} {o.Value}"))}");

        // Every balance equals the model and its ledger sum; reserved equals the open reservations created.
        var balances = await _data.QueryAsync(d => d.InventoryBalances.AsNoTracking().Where(b => products.Contains(b.ProductId)).ToListAsync());
        var ledger = await _data.QueryAsync(d => d.StockTransactions.AsNoTracking().Where(t => products.Contains(t.ProductId))
            .GroupBy(t => new { t.ProductId, t.WarehouseId }).Select(g => new { g.Key.ProductId, g.Key.WarehouseId, Sum = g.Sum(t => t.Quantity) }).ToListAsync());
        Assert.Equal(model.Count(m => m.Value.OnHand != 0 || m.Value.Reserved != 0), balances.Count(b => b.QuantityOnHand != 0 || b.QuantityReserved != 0));
        foreach (var b in balances)
        {
            var expected = Get(new StockKey(b.ProductId, b.WarehouseId));
            Assert.Equal(expected.OnHand, b.QuantityOnHand);
            Assert.Equal(expected.Reserved, b.QuantityReserved);
            Assert.Equal(b.QuantityOnHand, ledger.SingleOrDefault(l => l.ProductId == b.ProductId && l.WarehouseId == b.WarehouseId)?.Sum ?? 0);
        }

        // BalanceAfter is a running total per product+warehouse in ledger order.
        var rows = await _data.QueryAsync(d => d.StockTransactions.AsNoTracking().Where(t => products.Contains(t.ProductId)).OrderBy(t => t.StockTransactionId).ToListAsync());
        foreach (var g in rows.GroupBy(r => new { r.ProductId, r.WarehouseId }))
        {
            var running = 0m;
            foreach (var r in g) { running += r.Quantity; Assert.Equal(running, r.BalanceAfter); Assert.True(r.UnitCost >= 0); }
        }

        // R12 shows no difference (service as an Inventory Manager would run it).
        await using var readScope = await factory.ScopeForAsync(Users.Inventory);
        var reconciliation = readScope.ServiceProvider.GetRequiredService<IInventoryReconciliationService>();
        foreach (var w in warehouses)
        {
            var summary = await reconciliation.GetSummaryAsync(new ReconciliationFilter { WarehouseId = w });
            Assert.Equal(0, summary.Differences);
            Assert.True(summary.Checked > 0);
        }
    }

    private static decimal Qty(Random random, int min, int max) =>
        random.Next(4) == 0 ? Math.Round(min + (decimal)random.NextDouble() * (max - min), 4) : random.Next(min, max + 1);

    private static PostingRequest Adjustment(int sourceId, StockKey key, TransactionType type, decimal quantity, decimal? unitCost, bool setsAverage) => new()
    {
        SourceType = PostingSourceType.StockAdjustment, SourceId = sourceId, IdempotencyKey = Guid.NewGuid(),
        Lines = [new PostingLine { SourceLineId = 1, ProductId = key.ProductId, WarehouseId = key.WarehouseId, TransactionType = type,
            Quantity = quantity, UnitCost = unitCost, UpdatesAverageCost = setsAverage }],
    };

    private async Task<List<int>> CreateDispatchIdsAsync(int warehouseId, int productId, int count)
    {
        var (so, first) = await _data.CreateSalesDispatchAsync(warehouseId, productId, 1, 1);
        await using var scope = await factory.ScopeForAsync(Users.Inventory);
        var db = factory.Db(scope);
        var list = Enumerable.Range(0, count - 1).Select(_ => new Domain.Sales.SalesDispatch
        {
            DispatchNumber = "DT" + StockTestData.Unique(18), SalesOrderId = so.SalesOrderId, WarehouseId = warehouseId,
        }).ToList();
        db.SalesDispatches.AddRange(list);
        await db.SaveChangesAsync();
        return [first.SalesDispatchId, .. list.Select(d => d.SalesDispatchId)];
    }

    private async Task<List<int>> CreateTransferIdsAsync(int sourceId, int destinationId, int productId, int count)
    {
        await using var scope = await factory.ScopeForAsync(Users.Inventory);
        var db = factory.Db(scope);
        var list = Enumerable.Range(0, count).Select(_ => new Domain.Inventory.StockTransfer
        {
            TransferNumber = "TT" + StockTestData.Unique(18), SourceWarehouseId = sourceId, DestinationWarehouseId = destinationId,
        }).ToList();
        db.StockTransfers.AddRange(list);
        await db.SaveChangesAsync();
        _ = productId;
        return list.Select(t => t.StockTransferId).ToList();
    }
}
