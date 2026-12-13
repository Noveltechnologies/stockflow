using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;

namespace StockFlow.Application.MasterData;

/// <summary>
/// Read-only queries behind the deactivation guards (M3-07): stock on hand per warehouse and open documents by
/// number. Blockers are listed regardless of the caller's warehouse scope so the reason is never hidden.
/// </summary>
internal static class DeactivationChecks
{
    private const int MaxDocuments = 20;

    /// <summary>BR-MD-06: stock on hand anywhere, or the product on an open PO, SO, transfer or adjustment.</summary>
    public static async Task<List<DeactivationBlocker>> ForProductAsync(IStockFlowDbContext db, int productId, CancellationToken ct)
    {
        var result = new List<DeactivationBlocker>();
        var stock = await db.InventoryBalances.AsNoTracking()
            .Where(b => b.ProductId == productId && b.QuantityOnHand != 0)
            .OrderBy(b => b.Warehouse!.Name)
            .Select(b => new { b.Warehouse!.Name, b.QuantityOnHand, Unit = b.Product!.UnitOfMeasure!.Code })
            .ToListAsync(ct);
        result.AddRange(stock.Select(s => new DeactivationBlocker("stock", s.Name,
            $"{s.QuantityOnHand.ToString("#,0.####", System.Globalization.CultureInfo.InvariantCulture)} {s.Unit} on hand at {s.Name}")));

        var pos = await db.PurchaseOrders.AsNoTracking()
            .Where(p => OpenStatuses.PurchaseOrders.Contains(p.Status) && p.Items.Any(i => i.ProductId == productId))
            .OrderBy(p => p.PoNumber).Select(p => p.PoNumber).Take(MaxDocuments).ToListAsync(ct);
        var sos = await db.SalesOrders.AsNoTracking()
            .Where(s => OpenStatuses.SalesOrders.Contains(s.Status) && s.Items.Any(i => i.ProductId == productId))
            .OrderBy(s => s.SoNumber).Select(s => s.SoNumber).Take(MaxDocuments).ToListAsync(ct);
        var trfs = await db.StockTransfers.AsNoTracking()
            .Where(t => OpenStatuses.Transfers.Contains(t.Status) && t.Items.Any(i => i.ProductId == productId))
            .OrderBy(t => t.TransferNumber).Select(t => t.TransferNumber).Take(MaxDocuments).ToListAsync(ct);
        var adjs = await db.StockAdjustments.AsNoTracking()
            .Where(a => OpenStatuses.Adjustments.Contains(a.Status) && a.Items.Any(i => i.ProductId == productId))
            .OrderBy(a => a.AdjustmentNumber).Select(a => a.AdjustmentNumber).Take(MaxDocuments).ToListAsync(ct);
        AddDocuments(result, "purchaseOrder", "open purchase order", pos);
        AddDocuments(result, "salesOrder", "open sales order", sos);
        AddDocuments(result, "transfer", "open transfer", trfs);
        AddDocuments(result, "adjustment", "open adjustment", adjs);
        return result;
    }

    /// <summary>BR-MD-07: any product with stock there, or any open document (incl. in-transit transfers) referencing it.</summary>
    public static async Task<List<DeactivationBlocker>> ForWarehouseAsync(IStockFlowDbContext db, int warehouseId, CancellationToken ct)
    {
        var result = new List<DeactivationBlocker>();
        var stock = await db.InventoryBalances.AsNoTracking()
            .Where(b => b.WarehouseId == warehouseId && b.QuantityOnHand != 0)
            .OrderBy(b => b.Product!.Sku)
            .Select(b => new { b.Product!.Sku, b.QuantityOnHand, Unit = b.Product.UnitOfMeasure!.Code })
            .Take(MaxDocuments + 1).ToListAsync(ct);
        foreach (var s in stock.Take(MaxDocuments))
            result.Add(new DeactivationBlocker("stock", s.Sku,
                $"{s.Sku}: {s.QuantityOnHand.ToString("#,0.####", System.Globalization.CultureInfo.InvariantCulture)} {s.Unit} on hand"));
        if (stock.Count > MaxDocuments)
        {
            var total = await db.InventoryBalances.CountAsync(b => b.WarehouseId == warehouseId && b.QuantityOnHand != 0, ct);
            result.Add(new DeactivationBlocker("stock", "more", $"and {total - MaxDocuments} more products with stock"));
        }

        var pos = await db.PurchaseOrders.AsNoTracking()
            .Where(p => p.WarehouseId == warehouseId && OpenStatuses.PurchaseOrders.Contains(p.Status))
            .OrderBy(p => p.PoNumber).Select(p => p.PoNumber).Take(MaxDocuments).ToListAsync(ct);
        var sos = await db.SalesOrders.AsNoTracking()
            .Where(s => s.WarehouseId == warehouseId && OpenStatuses.SalesOrders.Contains(s.Status))
            .OrderBy(s => s.SoNumber).Select(s => s.SoNumber).Take(MaxDocuments).ToListAsync(ct);
        var trfs = await db.StockTransfers.AsNoTracking()
            .Where(t => (t.SourceWarehouseId == warehouseId || t.DestinationWarehouseId == warehouseId) && OpenStatuses.Transfers.Contains(t.Status))
            .OrderBy(t => t.TransferNumber).Select(t => t.TransferNumber).Take(MaxDocuments).ToListAsync(ct);
        var adjs = await db.StockAdjustments.AsNoTracking()
            .Where(a => a.WarehouseId == warehouseId && OpenStatuses.Adjustments.Contains(a.Status))
            .OrderBy(a => a.AdjustmentNumber).Select(a => a.AdjustmentNumber).Take(MaxDocuments).ToListAsync(ct);
        var grns = await db.GoodsReceipts.AsNoTracking()
            .Where(g => g.WarehouseId == warehouseId && OpenStatuses.PostedDocuments.Contains(g.Status))
            .OrderBy(g => g.GrnNumber).Select(g => g.GrnNumber).Take(MaxDocuments).ToListAsync(ct);
        var dsps = await db.SalesDispatches.AsNoTracking()
            .Where(d => d.WarehouseId == warehouseId && OpenStatuses.PostedDocuments.Contains(d.Status))
            .OrderBy(d => d.DispatchNumber).Select(d => d.DispatchNumber).Take(MaxDocuments).ToListAsync(ct);
        AddDocuments(result, "purchaseOrder", "open purchase order", pos);
        AddDocuments(result, "salesOrder", "open sales order", sos);
        AddDocuments(result, "transfer", "open transfer", trfs);
        AddDocuments(result, "adjustment", "open adjustment", adjs);
        AddDocuments(result, "goodsReceipt", "draft goods receipt", grns);
        AddDocuments(result, "dispatch", "draft dispatch", dsps);
        return result;
    }

    /// <summary>BR-MD-08: open purchase orders of the supplier.</summary>
    public static async Task<List<DeactivationBlocker>> ForSupplierAsync(IStockFlowDbContext db, int supplierId, CancellationToken ct)
    {
        var pos = await db.PurchaseOrders.AsNoTracking()
            .Where(p => p.SupplierId == supplierId && OpenStatuses.PurchaseOrders.Contains(p.Status))
            .OrderBy(p => p.PoNumber).Select(p => p.PoNumber).Take(MaxDocuments).ToListAsync(ct);
        var result = new List<DeactivationBlocker>();
        AddDocuments(result, "purchaseOrder", "open purchase order", pos);
        return result;
    }

    /// <summary>BR-MD-08: open sales orders of the customer.</summary>
    public static async Task<List<DeactivationBlocker>> ForCustomerAsync(IStockFlowDbContext db, int customerId, CancellationToken ct)
    {
        var sos = await db.SalesOrders.AsNoTracking()
            .Where(s => s.CustomerId == customerId && OpenStatuses.SalesOrders.Contains(s.Status))
            .OrderBy(s => s.SoNumber).Select(s => s.SoNumber).Take(MaxDocuments).ToListAsync(ct);
        var result = new List<DeactivationBlocker>();
        AddDocuments(result, "salesOrder", "open sales order", sos);
        return result;
    }

    /// <summary>BR-MD-04: active products in the category or active sub-categories below it.</summary>
    public static async Task<List<DeactivationBlocker>> ForCategoryAsync(IStockFlowDbContext db, int categoryId, CancellationToken ct)
    {
        var result = new List<DeactivationBlocker>();
        var products = await db.Products.AsNoTracking().Where(p => p.CategoryId == categoryId && p.IsActive)
            .OrderBy(p => p.Sku).Select(p => p.Sku).Take(MaxDocuments + 1).ToListAsync(ct);
        if (products.Count > 0)
        {
            var count = await db.Products.CountAsync(p => p.CategoryId == categoryId && p.IsActive, ct);
            result.Add(new DeactivationBlocker("product", string.Join(", ", products.Take(MaxDocuments)),
                $"{count} active product{(count == 1 ? "" : "s")} ({string.Join(", ", products.Take(MaxDocuments))}{(count > MaxDocuments ? ", ..." : "")})"));
        }
        var subs = await db.Categories.AsNoTracking().Where(c => c.ParentCategoryId == categoryId && c.IsActive)
            .OrderBy(c => c.Name).Select(c => c.Name).ToListAsync(ct);
        if (subs.Count > 0)
            result.Add(new DeactivationBlocker("subCategory", string.Join(", ", subs),
                $"{subs.Count} active sub-categor{(subs.Count == 1 ? "y" : "ies")} ({string.Join(", ", subs)})"));
        return result;
    }

    /// <summary>A unit used by active products can't be deactivated (keeps those products editable, BR-MD-03).</summary>
    public static async Task<List<DeactivationBlocker>> ForUnitAsync(IStockFlowDbContext db, int unitId, CancellationToken ct)
    {
        var result = new List<DeactivationBlocker>();
        var products = await db.Products.AsNoTracking().Where(p => p.UnitOfMeasureId == unitId && p.IsActive)
            .OrderBy(p => p.Sku).Select(p => p.Sku).Take(MaxDocuments + 1).ToListAsync(ct);
        if (products.Count > 0)
        {
            var count = await db.Products.CountAsync(p => p.UnitOfMeasureId == unitId && p.IsActive, ct);
            result.Add(new DeactivationBlocker("product", string.Join(", ", products.Take(MaxDocuments)),
                $"used by {count} active product{(count == 1 ? "" : "s")} ({string.Join(", ", products.Take(MaxDocuments))}{(count > MaxDocuments ? ", ..." : "")})"));
        }
        return result;
    }

    private static void AddDocuments(List<DeactivationBlocker> result, string kind, string label, List<string> numbers)
    {
        if (numbers.Count == 0) return;
        var plural = numbers.Count == 1 ? label : label + "s";
        result.Add(new DeactivationBlocker(kind, string.Join(", ", numbers), $"{plural} {string.Join(", ", numbers)}"));
    }
}
