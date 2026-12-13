using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Common;
using StockFlow.Application.Reports;
using StockFlow.Application.Reports.Definitions;
using StockFlow.Application.Security;
using StockFlow.Domain.Enums;

namespace StockFlow.Application.Dashboard;

public sealed record WarehouseValueDto(int WarehouseId, string Name, decimal Value);

public sealed record RecentMovementDto(
    long StockTransactionId, DateTime TransactionDate, string? DocumentNumber, string TypeLabel, string? DocumentRoute,
    string Sku, string ProductName, string WarehouseName, decimal Quantity);

/// <summary>
/// GET /dashboard (S-07, M8-01, U3). A null figure means the tile is hidden (no permission). All figures follow the
/// user's warehouse scope and the optional warehouse filter.
/// </summary>
public sealed record DashboardDto(
    int? WarehouseId,
    decimal? StockValue,
    int? LowStockCount,
    int? ActiveProducts,
    int? ActiveProductCategories,
    int? ActiveWarehouses,
    int? PurchaseOrdersAwaitingApproval,
    int? PurchaseOrdersOpenForReceipt,
    int? SalesOrdersAwaitingDispatch,
    int? TransfersInTransit,
    decimal? TransfersInTransitQuantity,
    int? AdjustmentsAwaitingApproval,
    IReadOnlyList<WarehouseValueDto>? StockByWarehouse,
    IReadOnlyList<RecentMovementDto>? RecentMovements);

public interface IDashboardService
{
    Task<DashboardDto> GetAsync(int? warehouseId, CancellationToken cancellationToken = default);
}

public sealed class DashboardService(IStockFlowDbContext db, ICurrentUser user, IAuthorizationGuard guard, IBusinessClock clock) : IDashboardService
{
    public async Task<DashboardDto> GetAsync(int? warehouseId, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.DashboardView);
        if (warehouseId is { } wid) guard.RequireWarehouse(wid);
        var ctx = new ReportContext(db, user, clock);
        var filter = new ReportFilter { WarehouseId = warehouseId };
        var ct = cancellationToken;

        decimal? stockValue = null;
        int? lowStock = null;
        int? transfersInTransit = null;
        decimal? transfersQuantity = null;
        int? adjustmentsAwaiting = null;
        IReadOnlyList<WarehouseValueDto>? byWarehouse = null;
        IReadOnlyList<RecentMovementDto>? recent = null;
        if (user.HasPermission(Permissions.InventoryView))
        {
            var balances = ctx.InWarehouse(db.InventoryBalances.AsNoTracking(), filter, b => b.WarehouseId);
            // BR-COST-06: Σ on hand × average cost, per warehouse (active warehouses only on the chart).
            var values = await balances.Where(b => b.QuantityOnHand != 0)
                .GroupBy(b => new { b.WarehouseId, b.Warehouse!.Name, b.Warehouse.IsActive })
                .Select(g => new { g.Key.WarehouseId, g.Key.Name, g.Key.IsActive, Value = g.Sum(b => b.QuantityOnHand * b.Product!.AverageCost) })
                .ToListAsync(ct);
            stockValue = Math.Round(values.Sum(v => v.Value), 2, MidpointRounding.AwayFromZero);
            byWarehouse = values.Where(v => v.IsActive).OrderByDescending(v => v.Value)
                .Select(v => new WarehouseValueDto(v.WarehouseId, v.Name, Math.Round(v.Value, 2, MidpointRounding.AwayFromZero))).ToList();
            lowStock = await LowStockReport.LowStock(ctx, filter).CountAsync(ct);

            var transfers = db.StockTransfers.AsNoTracking().Where(t => t.Status == TransferStatus.InTransit)
                .InScopeAny(user, t => t.SourceWarehouseId, t => t.DestinationWarehouseId);
            if (warehouseId is { } tw) transfers = transfers.Where(t => t.SourceWarehouseId == tw || t.DestinationWarehouseId == tw);
            transfersInTransit = await transfers.CountAsync(ct);
            transfersQuantity = await transfers.SelectMany(t => t.Items).SumAsync(i => (decimal?)i.QuantityDispatched, ct) ?? 0m;

            adjustmentsAwaiting = await ctx.InWarehouse(db.StockAdjustments.AsNoTracking(), filter, a => a.WarehouseId)
                .CountAsync(a => a.Status == AdjustmentStatus.Submitted, ct);

            var rows = await ctx.InWarehouse(db.StockTransactions.AsNoTracking(), filter, t => t.WarehouseId)
                .OrderByDescending(t => t.TransactionDate).ThenByDescending(t => t.StockTransactionId).Take(10)
                .Select(t => new { t.StockTransactionId, t.TransactionDate, t.TransactionType, t.SourceType, t.SourceId, t.Product!.Sku, Product = t.Product.Name, Warehouse = t.Warehouse!.Name, t.Quantity })
                .ToListAsync(ct);
            var numbers = await DocumentNumbers.ResolveAsync(db, rows.Select(r => (r.SourceType, r.SourceId)), ct);
            recent = rows.Select(r => new RecentMovementDto(r.StockTransactionId, r.TransactionDate, numbers.GetValueOrDefault((r.SourceType, r.SourceId)),
                ReportQueries.TypeLabel(r.TransactionType), DocumentNumbers.Route(r.SourceType, r.SourceId), r.Sku, r.Product, r.Warehouse, r.Quantity)).ToList();
        }

        int? activeProducts = null, activeCategories = null, activeWarehouses = null;
        if (user.HasPermission(Permissions.MasterDataView))
        {
            activeProducts = await db.Products.AsNoTracking().CountAsync(p => p.IsActive, ct);
            activeCategories = await db.Products.AsNoTracking().Where(p => p.IsActive).Select(p => p.CategoryId).Distinct().CountAsync(ct);
            activeWarehouses = await ctx.InWarehouse(db.Warehouses.AsNoTracking(), filter, w => w.WarehouseId).CountAsync(w => w.IsActive, ct);
        }

        int? poAwaiting = null, poOpen = null;
        if (user.HasPermission(Permissions.PurchaseOrdersView))
        {
            var pos = ctx.InWarehouse(db.PurchaseOrders.AsNoTracking(), filter, p => p.WarehouseId);
            poAwaiting = await pos.CountAsync(p => p.Status == PurchaseOrderStatus.Submitted, ct);
            poOpen = await pos.CountAsync(p => p.Status == PurchaseOrderStatus.Approved || p.Status == PurchaseOrderStatus.PartiallyReceived, ct);
        }

        int? soAwaiting = null;
        if (user.HasPermission(Permissions.SalesOrdersView))
            soAwaiting = await ctx.InWarehouse(db.SalesOrders.AsNoTracking(), filter, s => s.WarehouseId)
                .CountAsync(s => s.Status == SalesOrderStatus.Confirmed || s.Status == SalesOrderStatus.PartiallyDispatched, ct);

        return new DashboardDto(warehouseId, stockValue, lowStock, activeProducts, activeCategories, activeWarehouses, poAwaiting, poOpen, soAwaiting,
            transfersInTransit, transfersQuantity, adjustmentsAwaiting, byWarehouse, recent);
    }
}
