using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Numbering;
using StockFlow.Domain.Catalog;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Inventory;
using StockFlow.Domain.Purchasing;
using StockFlow.Domain.Sales;
using StockFlow.IntegrationTests.Infrastructure;

namespace StockFlow.IntegrationTests.Admin;

/// <summary>
/// One known data set for the report and dashboard tests, inserted directly (ledger, balances and documents) in two
/// fresh warehouses so other tests' data never interferes. Created once per test run.
///
/// Product A (min 200, avg cost 2.50) in W: opening +100 (3 days ago), today: GRN +50, dispatch −30, adjustment −5,
/// transfer out −10 → on hand 105, reserved 10. W2 received 8 of the 10 (variance 2). Product B (avg cost 10): opening
/// +20 in W. PO ordered 60 / received 50.
/// </summary>
internal sealed record ReportTestData(
    int WarehouseId, string WarehouseName, int Warehouse2Id, string Warehouse2Name, int CategoryId, string SkuA, string SkuB,
    string PoNumber, string GrnNumber, string SoNumber, string DispatchNumber, string AdjustmentNumber, string TransferNumber,
    DateOnly Today)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static ReportTestData? _instance;

    public static async Task<ReportTestData> GetAsync(StockFlowWebFactory factory)
    {
        await Gate.WaitAsync();
        try
        {
            return _instance ??= await CreateAsync(factory);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<ReportTestData> CreateAsync(StockFlowWebFactory factory)
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var db = factory.Db(scope);
        var numbers = scope.ServiceProvider.GetRequiredService<IDocumentNumberService>();
        var tag = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var adminId = (await db.Users.SingleAsync(u => u.Email == Users.Admin)).Id;
        var inventoryId = (await db.Users.SingleAsync(u => u.Email == Users.Inventory)).Id;
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        DateTime T(int k) => now.AddMilliseconds(-1000 + 150 * k); // today, in order
        var t0 = now.AddDays(-3);

        var w = new Warehouse { Code = "R" + tag, Name = "Report Depot " + tag, AddressLine1 = "1 Test Road", City = "Testville", Country = "Testland" };
        var w2 = new Warehouse { Code = "S" + tag, Name = "Report Annex " + tag, AddressLine1 = "2 Test Road", City = "Testville", Country = "Testland" };
        var parent = new Category { Name = "Rpt " + tag };
        var child = new Category { Name = "Rpt Sub " + tag, ParentCategory = parent };
        var unit = new UnitOfMeasure { Code = "U" + tag, Name = "Unit " + tag };
        var a = new Product { Sku = "RA-" + tag, Name = "Report bolt " + tag, Category = child, UnitOfMeasure = unit, MinimumStock = 200, AverageCost = 2.50m, HasTransactions = true };
        var b = new Product { Sku = "RB-" + tag, Name = "Report nut " + tag, Category = parent, UnitOfMeasure = unit, MinimumStock = 0, AverageCost = 10m, HasTransactions = true };
        var supplier = new Supplier { Code = "SUP" + tag, Name = "Supplier " + tag };
        var customer = new Customer { Code = "CUS" + tag, Name = "Customer " + tag };
        db.AddRange(w, w2, parent, child, unit, a, b, supplier, customer);
        await db.SaveChangesAsync();

        var po = new PurchaseOrder { PoNumber = await numbers.NextAsync(DocumentType.PO), SupplierId = supplier.SupplierId, WarehouseId = w.WarehouseId, OrderDate = today };
        po.Items.Add(new PurchaseOrderItem { LineNumber = 1, ProductId = a.ProductId, QuantityOrdered = 60, QuantityReceived = 50, UnitPrice = 2.50m });
        po.Submit(adminId, now, 1_000_000m);
        var grn = new GoodsReceipt { GrnNumber = await numbers.NextAsync(DocumentType.GRN), PurchaseOrder = po, WarehouseId = w.WarehouseId };
        grn.Items.Add(new GoodsReceiptItem { PurchaseOrderItem = po.Items[0], ProductId = a.ProductId, QuantityReceived = 50, UnitCost = 2.50m });
        grn.MarkPosted(adminId, T(1));

        var so = new SalesOrder { SoNumber = await numbers.NextAsync(DocumentType.SO), CustomerId = customer.CustomerId, WarehouseId = w.WarehouseId, OrderDate = today };
        so.Items.Add(new SalesOrderItem { LineNumber = 1, ProductId = a.ProductId, QuantityOrdered = 30, QuantityDispatched = 30, UnitPrice = 5m });
        so.Confirm(adminId, now);
        var dispatch = new SalesDispatch { DispatchNumber = await numbers.NextAsync(DocumentType.DSP), SalesOrder = so, WarehouseId = w.WarehouseId };
        dispatch.Items.Add(new SalesDispatchItem { SalesOrderItem = so.Items[0], ProductId = a.ProductId, QuantityDispatched = 30, UnitCost = 2.50m });
        dispatch.MarkPosted(adminId, T(2));

        var adjustment = new StockAdjustment { AdjustmentNumber = await numbers.NextAsync(DocumentType.ADJ), WarehouseId = w.WarehouseId, Reason = AdjustmentReason.CountCorrection };
        adjustment.Items.Add(new StockAdjustmentItem { ProductId = a.ProductId, Mode = AdjustmentLineMode.Change, QuantityChange = -5, PostedQuantityChange = -5, UnitCost = 2.50m });
        adjustment.Submit(inventoryId, T(3), requiresApproval: false);

        var transfer = new StockTransfer { TransferNumber = await numbers.NextAsync(DocumentType.TRF), SourceWarehouseId = w.WarehouseId, DestinationWarehouseId = w2.WarehouseId };
        transfer.Items.Add(new StockTransferItem { ProductId = a.ProductId, QuantityRequested = 10, QuantityDispatched = 10, QuantityReceived = 8, UnitCost = 2.50m, VarianceReason = "Damaged" });
        transfer.Submit(inventoryId, now);
        transfer.Approve(adminId, now);
        transfer.MarkDispatched(inventoryId, T(4));
        transfer.MarkReceived(adminId, T(5));

        db.AddRange(po, grn, so, dispatch, adjustment, transfer);
        await db.SaveChangesAsync();

        void Post(PostingSourceType type, int sourceId, DateTime at, params (Product P, Warehouse W, TransactionType T, decimal Q, decimal Cost, decimal After)[] lines)
        {
            var posting = new StockPosting { SourceType = type, SourceId = sourceId, IdempotencyKey = Guid.NewGuid(), PostedAt = at, PostedBy = adminId };
            var line = 0;
            foreach (var l in lines)
                posting.Transactions.Add(new StockTransaction
                {
                    Product = l.P, Warehouse = l.W, TransactionType = l.T, Quantity = l.Q, UnitCost = l.Cost, BalanceAfter = l.After,
                    SourceType = type, SourceId = sourceId, SourceLineId = ++line, TransactionDate = at,
                });
            db.StockPostings.Add(posting);
        }

        var fakeOpening = Random.Shared.Next(1_000_000_000, int.MaxValue);
        Post(PostingSourceType.StockAdjustment, fakeOpening, t0, (a, w, TransactionType.OpeningStock, 100, 2.5m, 100), (b, w, TransactionType.OpeningStock, 20, 10m, 20));
        Post(PostingSourceType.GoodsReceipt, grn.GoodsReceiptId, T(1), (a, w, TransactionType.PurchaseReceipt, 50, 2.5m, 150));
        Post(PostingSourceType.SalesDispatch, dispatch.SalesDispatchId, T(2), (a, w, TransactionType.SalesDispatch, -30, 2.5m, 120));
        Post(PostingSourceType.StockAdjustment, adjustment.StockAdjustmentId, T(3), (a, w, TransactionType.AdjustmentDecrease, -5, 2.5m, 115));
        Post(PostingSourceType.TransferDispatch, transfer.StockTransferId, T(4), (a, w, TransactionType.TransferOut, -10, 2.5m, 105));
        Post(PostingSourceType.TransferReceipt, transfer.StockTransferId, T(5), (a, w2, TransactionType.TransferIn, 8, 2.5m, 8));
        db.InventoryBalances.AddRange(
            new InventoryBalance { Product = a, Warehouse = w, QuantityOnHand = 105, QuantityReserved = 10, LastUpdatedAt = now },
            new InventoryBalance { Product = b, Warehouse = w, QuantityOnHand = 20, LastUpdatedAt = now },
            new InventoryBalance { Product = a, Warehouse = w2, QuantityOnHand = 8, LastUpdatedAt = now });
        await db.SaveChangesAsync();

        return new ReportTestData(w.WarehouseId, w.Name, w2.WarehouseId, w2.Name, parent.CategoryId, a.Sku, b.Sku, po.PoNumber, grn.GrnNumber,
            so.SoNumber, dispatch.DispatchNumber, adjustment.AdjustmentNumber, transfer.TransferNumber, today);
    }
}
