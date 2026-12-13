using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.MasterData.Categories;
using StockFlow.Application.MasterData.Products;
using StockFlow.Application.MasterData.Units;
using StockFlow.Domain.Catalog;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Inventory;
using StockFlow.Domain.Purchasing;
using StockFlow.IntegrationTests.Infrastructure;

namespace StockFlow.IntegrationTests.MasterData;

/// <summary>Arrange helpers for master-data tests. Codes get a unique suffix because the collection shares one database.</summary>
internal static class MasterDataArrange
{
    public static string Unique(string prefix) => $"{prefix}{Guid.NewGuid().ToString("N")[..8]}".ToUpperInvariant();

    public static async Task<ProductDto> CreateProductAsync(this StockFlowWebFactory factory, string? sku = null, bool allowsDecimal = false)
    {
        await using var scope = await factory.ScopeForAsync(Users.Inventory);
        var sp = scope.ServiceProvider;
        var category = await sp.GetRequiredService<ICategoryService>().CreateAsync(new CategorySaveRequest(Unique("Cat "), null));
        var unit = await sp.GetRequiredService<IUnitOfMeasureService>().CreateAsync(new UnitOfMeasureSaveRequest(Unique("U")[..8], "Unit", allowsDecimal));
        return await sp.GetRequiredService<IProductService>().CreateAsync(new ProductSaveRequest
        {
            Sku = sku ?? Unique("sku-"), Name = "Test product", CategoryId = category.CategoryId, UnitOfMeasureId = unit.UnitOfMeasureId, MinimumStock = 5,
        });
    }

    public static async Task<int> WarehouseIdAsync(this StockFlowWebFactory factory, string code)
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        return await factory.Db(scope).Warehouses.Where(w => w.Code == code).Select(w => w.WarehouseId).SingleAsync();
    }

    /// <summary>Simulates a posted opening-stock receipt: posting + ledger row + balance (tests may write these directly).</summary>
    public static async Task AddStockAsync(this StockFlowWebFactory factory, int productId, int warehouseId, decimal quantity, decimal unitCost = 2m)
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var db = factory.Db(scope);
        var now = DateTime.UtcNow;
        var posting = new StockPosting
        {
            SourceType = PostingSourceType.StockAdjustment, SourceId = Random.Shared.Next(1_000_000, int.MaxValue), IdempotencyKey = Guid.NewGuid(),
            PostedAt = now, PostedBy = Guid.Empty,
        };
        posting.Transactions.Add(new StockTransaction
        {
            ProductId = productId, WarehouseId = warehouseId, TransactionType = TransactionType.OpeningStock, Quantity = quantity, UnitCost = unitCost,
            BalanceAfter = quantity, SourceType = PostingSourceType.StockAdjustment, SourceId = posting.SourceId, SourceLineId = 1, TransactionDate = now,
        });
        db.StockPostings.Add(posting);
        db.Set<InventoryBalance>().Add(new InventoryBalance { ProductId = productId, WarehouseId = warehouseId, QuantityOnHand = quantity, LastUpdatedAt = now });
        var product = await db.Products.SingleAsync(p => p.ProductId == productId);
        product.HasTransactions = true;
        product.AverageCost = unitCost;
        await db.SaveChangesAsync();
    }

    /// <summary>Adds a Draft (open) purchase order for the product at the warehouse; returns (PO number, supplier id).</summary>
    public static async Task<(string Number, int SupplierId)> AddOpenPurchaseOrderAsync(this StockFlowWebFactory factory, int productId, int warehouseId, int? supplierId = null)
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var db = factory.Db(scope);
        if (supplierId is null)
        {
            var supplier = new Supplier { Code = Unique("SUP"), Name = "Test supplier" };
            db.Suppliers.Add(supplier);
            await db.SaveChangesAsync();
            supplierId = supplier.SupplierId;
        }
        var number = Unique("PO-TEST-");
        db.PurchaseOrders.Add(new PurchaseOrder
        {
            PoNumber = number, SupplierId = supplierId.Value, WarehouseId = warehouseId, OrderDate = DateOnly.FromDateTime(DateTime.UtcNow),
            Items = [new PurchaseOrderItem { LineNumber = 1, ProductId = productId, QuantityOrdered = 10, UnitPrice = 1, GrossAmount = 10, LineTotal = 10 }],
        });
        await db.SaveChangesAsync();
        return (number, supplierId.Value);
    }
}
