using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Common;
using StockFlow.Application.Security;
using StockFlow.Domain.Enums;

namespace StockFlow.Application.MasterData.Products;

/// <summary>Stock tab row of a warehouse (S-14, as S-19 filtered to the warehouse).</summary>
public sealed record WarehouseStockRowDto
{
    public int ProductId { get; init; }
    public string Sku { get; init; } = "";
    public string ProductName { get; init; } = "";
    public string CategoryPath { get; init; } = "";
    public string UnitCode { get; init; } = "";
    public decimal OnHand { get; init; }
    public decimal Reserved { get; init; }
    public decimal Available { get; init; }
    public decimal InTransitIncoming { get; init; }
    public decimal Minimum { get; init; }
    public decimal AverageCost { get; init; }
    public decimal Value { get; init; }
    public bool IsLow { get; init; }
}

/// <summary>
/// Read-only queries over balances, the ledger, transfers and orders for the master-data detail tabs. It never
/// writes those tables (BR-INV-01). The posting module's IInventoryQueryService can replace it later.
/// </summary>
public interface IProductInventoryQueryService
{
    Task<IReadOnlyList<ProductStockRowDto>> GetProductStockAsync(int productId, CancellationToken cancellationToken = default);
    Task<PagedResult<StockMovementDto>> GetProductMovementsAsync(int productId, PageRequest page, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<OpenOrderLineDto>> GetProductOpenOrdersAsync(int productId, CancellationToken cancellationToken = default);
    Task<PagedResult<WarehouseStockRowDto>> GetWarehouseStockAsync(int warehouseId, bool hideZero, PageRequest page, CancellationToken cancellationToken = default);
}

public sealed class ProductInventoryQueryService(IStockFlowDbContext db, ICurrentUser user, IAuthorizationGuard guard) : IProductInventoryQueryService
{
    public async Task<IReadOnlyList<ProductStockRowDto>> GetProductStockAsync(int productId, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.InventoryView);
        var product = await db.Products.AsNoTracking().Where(p => p.ProductId == productId)
            .Select(p => new { p.MinimumStock }).FirstOrNotFoundAsync(cancellationToken);

        var balances = await db.InventoryBalances.AsNoTracking().Where(b => b.ProductId == productId)
            .InScope(user, b => b.WarehouseId)
            .Select(b => new { b.WarehouseId, b.Warehouse!.Code, b.Warehouse.Name, b.QuantityOnHand, b.QuantityReserved })
            .ToListAsync(cancellationToken);
        var inTransit = await InTransitByDestination(productId).ToListAsync(cancellationToken);

        var warehouseIds = balances.Select(b => b.WarehouseId).Union(inTransit.Select(t => t.WarehouseId)).ToHashSet();
        var names = await db.Warehouses.AsNoTracking().Where(w => warehouseIds.Contains(w.WarehouseId))
            .Select(w => new { w.WarehouseId, w.Code, w.Name }).ToDictionaryAsync(w => w.WarehouseId, cancellationToken);

        return warehouseIds.Select(id =>
            {
                var b = balances.FirstOrDefault(x => x.WarehouseId == id);
                var onHand = b?.QuantityOnHand ?? 0m;
                var reserved = b?.QuantityReserved ?? 0m;
                var available = onHand - reserved;
                var incoming = inTransit.Where(t => t.WarehouseId == id).Sum(t => t.Quantity);
                var w = names[id];
                return new ProductStockRowDto(id, w.Code, w.Name, onHand, reserved, available, incoming, product.MinimumStock,
                    product.MinimumStock > 0 && b is not null && available < product.MinimumStock);
            })
            .OrderBy(r => r.WarehouseName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public async Task<PagedResult<StockMovementDto>> GetProductMovementsAsync(int productId, PageRequest page, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.InventoryView);
        _ = await db.Products.AsNoTracking().Where(p => p.ProductId == productId).Select(p => p.ProductId).FirstOrNotFoundAsync(cancellationToken);
        var query = db.StockTransactions.AsNoTracking().Where(t => t.ProductId == productId).InScope(user, t => t.WarehouseId);
        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderByDescending(t => t.TransactionDate).ThenByDescending(t => t.StockTransactionId)
            .Skip(page.Skip).Take(page.SafePageSize)
            .Select(t => new
            {
                t.StockTransactionId, t.TransactionDate, t.TransactionType, t.SourceType, t.SourceId, t.WarehouseId,
                WarehouseName = t.Warehouse!.Name, t.Quantity, t.BalanceAfter, t.UnitCost, t.ReversesTransactionId, t.CreatedBy,
            })
            .ToListAsync(cancellationToken);

        var numbers = await DocumentNumbersAsync(rows.Select(r => (r.SourceType, r.SourceId)).ToList(), cancellationToken);
        var userIds = rows.Select(r => r.CreatedBy).Distinct().ToList();
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName }).ToDictionaryAsync(u => u.Id, u => u.FullName, cancellationToken);

        var items = rows.Select(r =>
        {
            numbers.TryGetValue((r.SourceType, r.SourceId), out var doc);
            return new StockMovementDto(r.StockTransactionId, r.TransactionDate, EnumDisplay.Label(r.TransactionType), doc.Number, doc.Url,
                r.WarehouseId, r.WarehouseName, r.Quantity, r.BalanceAfter, r.UnitCost, r.ReversesTransactionId is not null,
                users.TryGetValue(r.CreatedBy, out var name) ? name : null);
        }).ToList();
        return new PagedResult<StockMovementDto>(items, page.SafePage, page.SafePageSize, total);
    }

    public async Task<IReadOnlyList<OpenOrderLineDto>> GetProductOpenOrdersAsync(int productId, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        _ = await db.Products.AsNoTracking().Where(p => p.ProductId == productId).Select(p => p.ProductId).FirstOrNotFoundAsync(cancellationToken);
        var result = new List<OpenOrderLineDto>();
        if (user.HasPermission(Permissions.PurchaseOrdersView))
        {
            var lines = await db.PurchaseOrderItems.AsNoTracking()
                .Where(i => i.ProductId == productId && i.QuantityReceived < i.QuantityOrdered)
                .Join(db.PurchaseOrders.AsNoTracking().Where(p => OpenStatuses.PurchaseOrders.Contains(p.Status)).InScope(user, p => p.WarehouseId),
                    i => i.PurchaseOrderId, p => p.PurchaseOrderId,
                    (i, p) => new { p.PurchaseOrderId, p.PoNumber, p.Status, p.OrderDate, Partner = p.Supplier!.Name, Warehouse = p.Warehouse!.Name, i.QuantityOrdered, i.QuantityReceived })
                .ToListAsync(cancellationToken);
            result.AddRange(lines.Select(l => new OpenOrderLineDto("Purchase order", l.PurchaseOrderId, l.PoNumber, $"/purchase-orders/{l.PurchaseOrderId}",
                EnumDisplay.Label(l.Status), l.OrderDate, l.Partner, l.Warehouse, l.QuantityOrdered, l.QuantityReceived, l.QuantityOrdered - l.QuantityReceived)));
        }
        if (user.HasPermission(Permissions.SalesOrdersView))
        {
            var lines = await db.SalesOrderItems.AsNoTracking()
                .Where(i => i.ProductId == productId && i.QuantityDispatched < i.QuantityOrdered)
                .Join(db.SalesOrders.AsNoTracking().Where(s => OpenStatuses.SalesOrders.Contains(s.Status)).InScope(user, s => s.WarehouseId),
                    i => i.SalesOrderId, s => s.SalesOrderId,
                    (i, s) => new { s.SalesOrderId, s.SoNumber, s.Status, s.OrderDate, Partner = s.Customer!.Name, Warehouse = s.Warehouse!.Name, i.QuantityOrdered, i.QuantityDispatched })
                .ToListAsync(cancellationToken);
            result.AddRange(lines.Select(l => new OpenOrderLineDto("Sales order", l.SalesOrderId, l.SoNumber, $"/sales-orders/{l.SalesOrderId}",
                EnumDisplay.Label(l.Status), l.OrderDate, l.Partner, l.Warehouse, l.QuantityOrdered, l.QuantityDispatched, l.QuantityOrdered - l.QuantityDispatched)));
        }
        return result.OrderByDescending(r => r.OrderDate).ThenBy(r => r.DocumentNumber).ToList();
    }

    public async Task<PagedResult<WarehouseStockRowDto>> GetWarehouseStockAsync(int warehouseId, bool hideZero, PageRequest page, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.InventoryView);
        _ = await db.Warehouses.AsNoTracking().Where(w => w.WarehouseId == warehouseId).Select(w => w.WarehouseId).FirstOrNotFoundAsync(cancellationToken);
        guard.RequireWarehouse(warehouseId);

        var balances = db.InventoryBalances.AsNoTracking().Where(b => b.WarehouseId == warehouseId);
        if (hideZero) balances = balances.Where(b => b.QuantityOnHand != 0 || b.QuantityReserved != 0);
        if (page.SearchTerm is { } s)
            balances = balances.Where(b => b.Product!.Sku.Contains(s) || b.Product.Name.Contains(s) || (b.Product.Barcode != null && b.Product.Barcode.Contains(s)));
        var inTransit = db.StockTransferItems.AsNoTracking()
            .Where(i => db.StockTransfers.Any(t => t.StockTransferId == i.StockTransferId && t.Status == TransferStatus.InTransit && t.DestinationWarehouseId == warehouseId));

        var rows = balances.Select(b => new WarehouseStockRowDto
        {
            ProductId = b.ProductId,
            Sku = b.Product!.Sku,
            ProductName = b.Product.Name,
            CategoryPath = b.Product.Category!.ParentCategory != null
                ? b.Product.Category.ParentCategory.Name + Categories.CategoryService.Separator + b.Product.Category.Name
                : b.Product.Category.Name,
            UnitCode = b.Product.UnitOfMeasure!.Code,
            OnHand = b.QuantityOnHand,
            Reserved = b.QuantityReserved,
            Available = b.QuantityOnHand - b.QuantityReserved,
            InTransitIncoming = inTransit.Where(i => i.ProductId == b.ProductId).Sum(i => (decimal?)(i.QuantityDispatched - i.QuantityReceived)) ?? 0m,
            Minimum = b.Product.MinimumStock,
            AverageCost = b.Product.AverageCost,
            Value = b.QuantityOnHand * b.Product.AverageCost,
            IsLow = b.Product.MinimumStock > 0 && b.QuantityOnHand - b.QuantityReserved < b.Product.MinimumStock,
        });
        var result = await rows.ToPagedResultAsync(page, "sku", cancellationToken);
        return result.Map(r => r with { Value = decimal.Round(r.Value, 2, MidpointRounding.AwayFromZero) });
    }

    /// <summary>BR-INV-11: dispatched (not yet received) quantity on In Transit transfers, by destination warehouse in scope.</summary>
    private IQueryable<InTransitRow> InTransitByDestination(int productId) =>
        db.StockTransferItems.AsNoTracking().Where(i => i.ProductId == productId)
            .Join(db.StockTransfers.AsNoTracking().Where(t => t.Status == TransferStatus.InTransit).InScope(user, t => t.DestinationWarehouseId),
                i => i.StockTransferId, t => t.StockTransferId,
                (i, t) => new { t.DestinationWarehouseId, Quantity = i.QuantityDispatched - i.QuantityReceived })
            .GroupBy(x => x.DestinationWarehouseId)
            .Select(g => new InTransitRow(g.Key, g.Sum(x => x.Quantity)));

    private sealed record InTransitRow(int WarehouseId, decimal Quantity);

    private async Task<Dictionary<(PostingSourceType, int), (string? Number, string? Url)>> DocumentNumbersAsync(
        List<(PostingSourceType Type, int Id)> sources, CancellationToken ct)
    {
        var result = new Dictionary<(PostingSourceType, int), (string?, string?)>();
        var grnIds = sources.Where(s => s.Type == PostingSourceType.GoodsReceipt).Select(s => s.Id).Distinct().ToList();
        var dspIds = sources.Where(s => s.Type == PostingSourceType.SalesDispatch).Select(s => s.Id).Distinct().ToList();
        var adjIds = sources.Where(s => s.Type == PostingSourceType.StockAdjustment).Select(s => s.Id).Distinct().ToList();
        var trfIds = sources.Where(s => s.Type is PostingSourceType.TransferDispatch or PostingSourceType.TransferReceipt).Select(s => s.Id).Distinct().ToList();
        if (grnIds.Count > 0)
            foreach (var g in await db.GoodsReceipts.AsNoTracking().Where(g => grnIds.Contains(g.GoodsReceiptId)).Select(g => new { g.GoodsReceiptId, g.GrnNumber }).ToListAsync(ct))
                result[(PostingSourceType.GoodsReceipt, g.GoodsReceiptId)] = (g.GrnNumber, $"/goods-receipts/{g.GoodsReceiptId}");
        if (dspIds.Count > 0)
            foreach (var d in await db.SalesDispatches.AsNoTracking().Where(d => dspIds.Contains(d.SalesDispatchId)).Select(d => new { d.SalesDispatchId, d.DispatchNumber }).ToListAsync(ct))
                result[(PostingSourceType.SalesDispatch, d.SalesDispatchId)] = (d.DispatchNumber, $"/dispatches/{d.SalesDispatchId}");
        if (adjIds.Count > 0)
            foreach (var a in await db.StockAdjustments.AsNoTracking().Where(a => adjIds.Contains(a.StockAdjustmentId)).Select(a => new { a.StockAdjustmentId, a.AdjustmentNumber }).ToListAsync(ct))
                result[(PostingSourceType.StockAdjustment, a.StockAdjustmentId)] = (a.AdjustmentNumber, $"/adjustments/{a.StockAdjustmentId}");
        if (trfIds.Count > 0)
            foreach (var t in await db.StockTransfers.AsNoTracking().Where(t => trfIds.Contains(t.StockTransferId)).Select(t => new { t.StockTransferId, t.TransferNumber }).ToListAsync(ct))
            {
                result[(PostingSourceType.TransferDispatch, t.StockTransferId)] = (t.TransferNumber, $"/transfers/{t.StockTransferId}");
                result[(PostingSourceType.TransferReceipt, t.StockTransferId)] = (t.TransferNumber, $"/transfers/{t.StockTransferId}");
            }
        return result;
    }
}
