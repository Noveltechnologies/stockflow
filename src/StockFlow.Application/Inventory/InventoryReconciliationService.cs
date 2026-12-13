using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Security;
using StockFlow.Domain.Enums;

namespace StockFlow.Application.Inventory;

/// <summary>R12 ledger reconciliation (BR-INV-08): every balance's on hand must equal the sum of its ledger rows.</summary>
public interface IInventoryReconciliationService
{
    /// <summary>GET /inventory/reconciliation: product, warehouse, balance on hand, ledger sum, difference. Permission Inventory.OpeningStock.</summary>
    Task<PagedResult<ReconciliationRowDto>> ListAsync(ReconciliationFilter filter, PageRequest page, CancellationToken cancellationToken = default);

    /// <summary>Counts of balances checked and differing for the same filter.</summary>
    Task<ReconciliationSummaryDto> GetSummaryAsync(ReconciliationFilter filter, CancellationToken cancellationToken = default);
}

/// <summary>
/// Nightly check run by the background job (M4-08): no signed-in user, all warehouses. Logs an error and writes a
/// system audit entry when the ledger and balances disagree, or reserved quantities differ from open SO reservations.
/// </summary>
public interface IReconciliationJobService
{
    Task<ReconciliationRunResult> RunAsync(CancellationToken cancellationToken = default);
}

public static class InventoryAuditActions
{
    public const string Reconcile = "Reconcile";
}

public sealed class InventoryReconciliationService(IStockFlowDbContext db, ICurrentUser user, IAuthorizationGuard guard, IBusinessClock clock)
    : IInventoryReconciliationService
{
    public async Task<PagedResult<ReconciliationRowDto>> ListAsync(ReconciliationFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.InventoryOpeningStock);
        return await Query(filter with { Search = filter.Search ?? page.SearchTerm }).ToPagedResultAsync(page, "-difference,sku,warehouseName", cancellationToken);
    }

    public async Task<ReconciliationSummaryDto> GetSummaryAsync(ReconciliationFilter filter, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.InventoryOpeningStock);
        var query = Query(filter with { DifferencesOnly = false });
        var total = await query.CountAsync(cancellationToken);
        var differences = await query.CountAsync(r => r.Difference != 0, cancellationToken);
        return new ReconciliationSummaryDto(total, differences, clock.UtcNow);
    }

    private IQueryable<ReconciliationRowDto> Query(ReconciliationFilter filter)
    {
        if (filter.WarehouseId is { } w) guard.RequireWarehouse(w);
        var balances = db.InventoryBalances.AsNoTracking().InScope(user, b => b.WarehouseId);
        if (filter.WarehouseId is { } wid) balances = balances.Where(b => b.WarehouseId == wid);
        var query = ReconciliationQueries.Rows(db, balances);
        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var s = filter.Search.Trim();
            query = query.Where(r => r.Sku.Contains(s) || r.ProductName.Contains(s));
        }
        if (filter.DifferencesOnly) query = query.Where(r => r.Difference != 0);
        return query;
    }
}

public sealed class ReconciliationJobService(IStockFlowDbContext db, IAuditWriter audit, IBusinessClock clock, ILogger<ReconciliationJobService> logger)
    : IReconciliationJobService
{
    public async Task<ReconciliationRunResult> RunAsync(CancellationToken cancellationToken = default)
    {
        var started = clock.UtcNow;
        var balances = db.InventoryBalances.AsNoTracking();
        var checkedCount = await balances.CountAsync(cancellationToken);
        var ledgerDifferences = await ReconciliationQueries.Rows(db, balances).Where(r => r.Difference != 0).ToListAsync(cancellationToken);

        // Ledger rows for a product+warehouse without a balance row (should never happen).
        var orphans = await db.StockTransactions.AsNoTracking()
            .GroupBy(t => new { t.ProductId, t.WarehouseId })
            .Where(g => !db.InventoryBalances.Any(b => b.ProductId == g.Key.ProductId && b.WarehouseId == g.Key.WarehouseId))
            .Select(g => new ReconciliationRowDto
            {
                ProductId = g.Key.ProductId,
                WarehouseId = g.Key.WarehouseId,
                Sku = db.Products.Where(p => p.ProductId == g.Key.ProductId).Select(p => p.Sku).FirstOrDefault() ?? "",
                WarehouseName = db.Warehouses.Where(w => w.WarehouseId == g.Key.WarehouseId).Select(w => w.Name).FirstOrDefault() ?? "",
                BalanceOnHand = 0,
                LedgerSum = g.Sum(t => t.Quantity),
                Difference = -g.Sum(t => t.Quantity),
            })
            .Where(r => r.LedgerSum != 0)
            .ToListAsync(cancellationToken);
        ledgerDifferences.AddRange(orphans);

        // BR-INV-09: reserved = Σ unfulfilled reservations on SOs in Confirmed or Partially Dispatched.
        var orderReservations =
            from so in db.SalesOrders
            where so.Status == SalesOrderStatus.Confirmed || so.Status == SalesOrderStatus.PartiallyDispatched
            from i in so.Items
            group i by new { i.ProductId, so.WarehouseId } into g
            select new { g.Key.ProductId, g.Key.WarehouseId, Reserved = g.Sum(i => i.QuantityReserved) };
        var reservationDifferences = await (
                from b in balances
                join r in orderReservations on new { P = b.ProductId, W = b.WarehouseId } equals new { P = r.ProductId, W = r.WarehouseId } into rs
                from r in rs.DefaultIfEmpty()
                let ordersReserved = (decimal?)r.Reserved ?? 0m
                where b.QuantityReserved != ordersReserved
                select new ReservationDifferenceDto(b.ProductId, b.WarehouseId, b.QuantityReserved, ordersReserved))
            .ToListAsync(cancellationToken);

        var result = new ReconciliationRunResult(started, checkedCount, ledgerDifferences, reservationDifferences);
        if (result.IsClean)
        {
            logger.LogInformation("Ledger reconciliation: {Count} balances checked, no differences", checkedCount);
            return result;
        }

        logger.LogError(
            "ALERT ledger reconciliation found {LedgerCount} ledger difference(s) and {ReservedCount} reservation difference(s) in {Count} balances. First: {First}",
            ledgerDifferences.Count, reservationDifferences.Count, checkedCount,
            ledgerDifferences.Select(d => $"product {d.ProductId} warehouse {d.WarehouseId}: balance {d.BalanceOnHand}, ledger {d.LedgerSum}").FirstOrDefault()
            ?? reservationDifferences.Select(d => $"product {d.ProductId} warehouse {d.WarehouseId}: reserved {d.BalanceReserved}, orders {d.OrdersReserved}").First());
        audit.Write(InventoryAuditActions.Reconcile, "InventoryBalance", "*",
            $"Reconciliation found {ledgerDifferences.Count} ledger and {reservationDifferences.Count} reservation difference(s)",
            new { LedgerDifferences = ledgerDifferences.Take(50), ReservationDifferences = reservationDifferences.Take(50) });
        await db.SaveChangesAsync(cancellationToken);
        return result;
    }
}

internal static class ReconciliationQueries
{
    /// <summary>Balance on hand vs Σ ledger quantity per balance row (correlated sum uses the (ProductId, WarehouseId, TransactionDate) index).</summary>
    public static IQueryable<ReconciliationRowDto> Rows(IStockFlowDbContext db, IQueryable<Domain.Inventory.InventoryBalance> balances)
    {
        var ledger =
            from t in db.StockTransactions
            group t by new { t.ProductId, t.WarehouseId } into g
            select new { g.Key.ProductId, g.Key.WarehouseId, Sum = g.Sum(t => t.Quantity) };
        return
            from b in balances
            join l in ledger on new { P = b.ProductId, W = b.WarehouseId } equals new { P = l.ProductId, W = l.WarehouseId } into ls
            from l in ls.DefaultIfEmpty()
            let sum = (decimal?)l.Sum ?? 0m
            select new ReconciliationRowDto
            {
                ProductId = b.ProductId,
                Sku = b.Product!.Sku,
                ProductName = b.Product.Name,
                WarehouseId = b.WarehouseId,
                WarehouseName = b.Warehouse!.Name,
                BalanceOnHand = b.QuantityOnHand,
                LedgerSum = sum,
                Difference = b.QuantityOnHand - sum,
            };
    }
}
