using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Inventory.Posting;
using StockFlow.Domain.Catalog;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Inventory;
using StockFlow.Domain.Purchasing;
using StockFlow.Domain.Sales;
using StockFlow.Infrastructure.Persistence;
using StockFlow.IntegrationTests.Infrastructure;

namespace StockFlow.IntegrationTests.Inventory;

/// <summary>
/// Arrange helpers for posting tests: own category, unit, products and (optionally) warehouses with unique codes,
/// plus minimal real source documents inserted through the DbContext (no document services exist in this module).
/// </summary>
internal sealed class StockTestData(StockFlowWebFactory factory)
{
    public static string Unique(int length = 10) => Guid.NewGuid().ToString("N")[..length].ToUpperInvariant();

    public async Task<int> WarehouseIdAsync(string code)
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        return await factory.Db(scope).Warehouses.Where(w => w.Code == code).Select(w => w.WarehouseId).SingleAsync();
    }

    public async Task<int> CreateWarehouseAsync(string? name = null)
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var db = factory.Db(scope);
        var code = "T" + Unique(12);
        var warehouse = new Warehouse { Code = code, Name = name ?? $"Test {code}", AddressLine1 = "1 Test Road", City = "Testville", Country = "Testland" };
        db.Warehouses.Add(warehouse);
        await db.SaveChangesAsync();
        return warehouse.WarehouseId;
    }

    public async Task<(int CategoryId, int UnitId)> CreateCategoryAndUnitAsync()
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var db = factory.Db(scope);
        var category = new Category { Name = "Test " + Unique(16) };
        var unit = new UnitOfMeasure { Code = "U" + Unique(8), Name = "Test unit", AllowsDecimal = true };
        db.Categories.Add(category);
        db.UnitsOfMeasure.Add(unit);
        await db.SaveChangesAsync();
        return (category.CategoryId, unit.UnitOfMeasureId);
    }

    public async Task<List<int>> CreateProductsAsync(int count, decimal minimumStock = 0, decimal averageCost = 0, int? categoryId = null)
    {
        var (defaultCategory, unit) = await CreateCategoryAndUnitAsync();
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var db = factory.Db(scope);
        var products = Enumerable.Range(0, count).Select(i => new Product
        {
            Sku = "T-" + Unique(14) + "-" + i,
            Name = $"Test product {i}",
            CategoryId = categoryId ?? defaultCategory,
            UnitOfMeasureId = unit,
            MinimumStock = minimumStock,
            AverageCost = averageCost,
        }).ToList();
        db.Products.AddRange(products);
        await db.SaveChangesAsync();
        return products.Select(p => p.ProductId).ToList();
    }

    public async Task<int> CreateProductAsync(decimal minimumStock = 0, decimal averageCost = 0) =>
        (await CreateProductsAsync(1, minimumStock, averageCost)).Single();

    /// <summary>Draft adjustment header (+ optional items) used as the posting source.</summary>
    public async Task<StockAdjustment> CreateAdjustmentAsync(int warehouseId, AdjustmentReason reason = AdjustmentReason.CountCorrection, params int[] productIds)
    {
        await using var scope = await factory.ScopeForAsync(Users.Inventory);
        var db = factory.Db(scope);
        var adjustment = NewAdjustment(warehouseId, reason, productIds);
        db.StockAdjustments.Add(adjustment);
        await db.SaveChangesAsync();
        return adjustment;
    }

    public static StockAdjustment NewAdjustment(int warehouseId, AdjustmentReason reason, params int[] productIds) => new()
    {
        AdjustmentNumber = "XT" + Unique(18),
        WarehouseId = warehouseId,
        Reason = reason,
        Items = productIds.Select(p => new StockAdjustmentItem { ProductId = p, Mode = AdjustmentLineMode.Change, QuantityChange = 1 }).ToList(),
    };

    /// <summary>Many adjustment headers in one round trip (randomized test).</summary>
    public async Task<List<int>> CreateAdjustmentIdsAsync(int warehouseId, int count)
    {
        await using var scope = await factory.ScopeForAsync(Users.Inventory);
        var db = factory.Db(scope);
        var list = Enumerable.Range(0, count).Select(_ => NewAdjustment(warehouseId, AdjustmentReason.CountCorrection)).ToList();
        db.StockAdjustments.AddRange(list);
        await db.SaveChangesAsync();
        return list.Select(a => a.StockAdjustmentId).ToList();
    }

    /// <summary>Approved PO with one line and a Draft goods receipt for it (no receipt when <paramref name="received"/> is 0).</summary>
    public async Task<(PurchaseOrder Po, GoodsReceipt Receipt)> CreatePurchaseReceiptAsync(int warehouseId, int productId, decimal ordered, decimal received, decimal unitPrice)
    {
        await using var scope = await factory.ScopeForAsync(Users.Inventory);
        var db = factory.Db(scope);
        var supplier = new Supplier { Code = "S" + Unique(12), Name = "Test supplier" };
        db.Suppliers.Add(supplier);
        await db.SaveChangesAsync();
        var po = new PurchaseOrder
        {
            PoNumber = "PT" + Unique(18), SupplierId = supplier.SupplierId, WarehouseId = warehouseId, OrderDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Items = [new PurchaseOrderItem { LineNumber = 1, ProductId = productId, QuantityOrdered = ordered, UnitPrice = unitPrice }],
        };
        po.Submit(Guid.NewGuid(), DateTime.UtcNow, approvalThreshold: decimal.MaxValue); // auto-approved
        db.PurchaseOrders.Add(po);
        await db.SaveChangesAsync();
        if (received == 0) return (po, null!); // open PO only
        var receipt = new GoodsReceipt
        {
            GrnNumber = "GT" + Unique(18), PurchaseOrderId = po.PurchaseOrderId, WarehouseId = warehouseId,
            Items = [new GoodsReceiptItem { PurchaseOrderItemId = po.Items[0].PurchaseOrderItemId, ProductId = productId, QuantityReceived = received, UnitCost = po.Items[0].NetUnitPrice }],
        };
        db.GoodsReceipts.Add(receipt);
        await db.SaveChangesAsync();
        return (po, receipt);
    }

    /// <summary>Confirmed SO (one line, reservation recorded on the line) and a Draft dispatch.</summary>
    public async Task<(SalesOrder So, SalesDispatch Dispatch)> CreateSalesDispatchAsync(int warehouseId, int productId, decimal ordered, decimal dispatch)
    {
        await using var scope = await factory.ScopeForAsync(Users.Inventory);
        var db = factory.Db(scope);
        var customer = new Customer { Code = "C" + Unique(12), Name = "Test customer" };
        db.Customers.Add(customer);
        await db.SaveChangesAsync();
        var so = new SalesOrder
        {
            SoNumber = "ST" + Unique(18), CustomerId = customer.CustomerId, WarehouseId = warehouseId, OrderDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Items = [new SalesOrderItem { LineNumber = 1, ProductId = productId, QuantityOrdered = ordered, UnitPrice = 10 }],
        };
        so.Confirm(Guid.NewGuid(), DateTime.UtcNow);
        db.SalesOrders.Add(so);
        await db.SaveChangesAsync();
        var dispatchDoc = new SalesDispatch
        {
            DispatchNumber = "DT" + Unique(18), SalesOrderId = so.SalesOrderId, WarehouseId = warehouseId,
            Items = [new SalesDispatchItem { SalesOrderItemId = so.Items[0].SalesOrderItemId, ProductId = productId, QuantityDispatched = dispatch }],
        };
        db.SalesDispatches.Add(dispatchDoc);
        await db.SaveChangesAsync();
        return (so, dispatchDoc);
    }

    /// <summary>Transfer in a given status with one line (dispatched quantity set for In Transit).</summary>
    public async Task<StockTransfer> CreateTransferAsync(int sourceId, int destinationId, int productId, decimal requested, decimal dispatched,
        TransferStatus status, DateTime? dispatchedAtUtc = null)
    {
        await using var scope = await factory.ScopeForAsync(Users.Inventory);
        var db = factory.Db(scope);
        var transfer = new StockTransfer
        {
            TransferNumber = "TT" + Unique(18), SourceWarehouseId = sourceId, DestinationWarehouseId = destinationId,
            Items = [new StockTransferItem { ProductId = productId, QuantityRequested = requested, QuantityDispatched = dispatched }],
        };
        transfer.Submit(Guid.NewGuid(), DateTime.UtcNow);
        transfer.Approve(Guid.NewGuid(), DateTime.UtcNow);
        if (status == TransferStatus.InTransit) transfer.MarkDispatched(Guid.NewGuid(), dispatchedAtUtc ?? DateTime.UtcNow);
        else if (status != TransferStatus.Approved) transfer.ForceStatus(status);
        db.StockTransfers.Add(transfer);
        await db.SaveChangesAsync();
        return transfer;
    }

    // ------------------------------------------------------------- engine shortcuts

    /// <summary>Opening stock via the engine (adjustment, sets the average, BR-ADJ-06).</summary>
    public async Task<PostingResult> OpeningStockAsync(int productId, int warehouseId, decimal quantity, decimal unitCost)
    {
        var adjustment = await CreateAdjustmentAsync(warehouseId, AdjustmentReason.OpeningStock, productId);
        return await PostAsync(new PostingRequest
        {
            SourceType = PostingSourceType.StockAdjustment, SourceId = adjustment.StockAdjustmentId, IdempotencyKey = Guid.NewGuid(),
            Lines = [new PostingLine { SourceLineId = adjustment.Items[0].StockAdjustmentItemId, ProductId = productId, WarehouseId = warehouseId,
                TransactionType = TransactionType.OpeningStock, Quantity = quantity, UnitCost = unitCost, UpdatesAverageCost = true }],
        });
    }

    /// <summary>Adjustment decrease (negative quantity) or increase at average via the engine.</summary>
    public async Task<PostingResult> AdjustAsync(int productId, int warehouseId, decimal change)
    {
        var adjustment = await CreateAdjustmentAsync(warehouseId, AdjustmentReason.CountCorrection, productId);
        return await PostAsync(AdjustmentRequest(adjustment, productId, warehouseId, change));
    }

    public static PostingRequest AdjustmentRequest(StockAdjustment adjustment, int productId, int warehouseId, decimal change, Guid? key = null) => new()
    {
        SourceType = PostingSourceType.StockAdjustment, SourceId = adjustment.StockAdjustmentId, IdempotencyKey = key ?? Guid.NewGuid(),
        DocumentNumber = adjustment.AdjustmentNumber,
        Lines = [new PostingLine { SourceLineId = adjustment.Items.FirstOrDefault()?.StockAdjustmentItemId ?? 1, ProductId = productId, WarehouseId = warehouseId,
            TransactionType = change > 0 ? TransactionType.AdjustmentIncrease : TransactionType.AdjustmentDecrease, Quantity = change }],
    };

    public async Task<PostingResult> PostAsync(PostingRequest request, string user = Users.Inventory)
    {
        await using var scope = await factory.ScopeForAsync(user);
        return await scope.ServiceProvider.GetRequiredService<IPostingService>().PostAsync(request);
    }

    public async Task<T> WithEngineAsync<T>(Func<IPostingService, Task<T>> action, string user = Users.Inventory)
    {
        await using var scope = await factory.ScopeForAsync(user);
        return await action(scope.ServiceProvider.GetRequiredService<IPostingService>());
    }

    public async Task WithEngineAsync(Func<IPostingService, Task> action, string user = Users.Inventory)
    {
        await using var scope = await factory.ScopeForAsync(user);
        await action(scope.ServiceProvider.GetRequiredService<IPostingService>());
    }

    // ------------------------------------------------------------- assertions data

    public async Task<InventoryBalance?> BalanceAsync(int productId, int warehouseId)
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        return await factory.Db(scope).InventoryBalances.AsNoTracking().SingleOrDefaultAsync(b => b.ProductId == productId && b.WarehouseId == warehouseId);
    }

    public async Task<Product> ProductAsync(int productId)
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        return await factory.Db(scope).Products.AsNoTracking().SingleAsync(p => p.ProductId == productId);
    }

    public async Task<List<StockTransaction>> LedgerAsync(int productId)
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        return await factory.Db(scope).StockTransactions.AsNoTracking().Where(t => t.ProductId == productId).OrderBy(t => t.StockTransactionId).ToListAsync();
    }

    public async Task<T> QueryAsync<T>(Func<StockFlowDbContext, Task<T>> query)
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        return await query(factory.Db(scope));
    }
}
