using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Common;
using StockFlow.Application.Security;
using StockFlow.Domain.Enums;

namespace StockFlow.Application.Inventory;

/// <summary>
/// Inventory read side (S-19..S-22, R01/R03/R04/R07, product Stock and Movements tabs). Read-only: never writes
/// balances or the ledger. Permission Inventory.View; every query is limited to the user's warehouses and an explicit
/// out-of-scope warehouse or record is 404 (BR-GEN-09).
/// </summary>
public interface IInventoryQueryService
{
    /// <summary>GET /inventory/balances (S-19): per product+warehouse or per product with warehouse child rows.</summary>
    Task<PagedResult<StockBalanceListItemDto>> ListBalancesAsync(StockBalanceFilter filter, PageRequest page, CancellationToken cancellationToken = default);

    /// <summary>Footer totals of on hand, reserved, available, incoming and value for all filtered rows.</summary>
    Task<StockBalanceTotalsDto> GetBalanceTotalsAsync(StockBalanceFilter filter, CancellationToken cancellationToken = default);

    /// <summary>GET /inventory/balances/{productId}/{warehouseId}; 404 when missing or out of scope.</summary>
    Task<StockBalanceDto> GetBalanceAsync(int productId, int warehouseId, CancellationToken cancellationToken = default);

    /// <summary>GET /inventory/low-stock (S-21, BR-INV-10) with open PO quantity.</summary>
    Task<PagedResult<LowStockItemDto>> ListLowStockAsync(LowStockFilter filter, PageRequest page, CancellationToken cancellationToken = default);

    /// <summary>GET /inventory/in-transit (S-22, BR-INV-11): lines of transfers In Transit, days in transit, &gt; 7 days flagged.</summary>
    Task<PagedResult<InTransitItemDto>> ListInTransitAsync(InTransitFilter filter, PageRequest page, CancellationToken cancellationToken = default);

    /// <summary>GET /stock-transactions (S-20, R04). Default date range: this month in the business time zone.</summary>
    Task<PagedResult<StockTransactionListItemDto>> ListTransactionsAsync(StockTransactionFilter filter, PageRequest page, CancellationToken cancellationToken = default);

    /// <summary>GET /stock-transactions/{id}; 404 when missing or out of scope.</summary>
    Task<StockTransactionDto> GetTransactionAsync(long stockTransactionId, CancellationToken cancellationToken = default);

    /// <summary>Product detail Stock tab: per warehouse in scope on hand, reserved, available, incoming, minimum, low flag.</summary>
    Task<ProductStockDto> GetProductStockAsync(int productId, CancellationToken cancellationToken = default);

    /// <summary>Product detail Movements tab: the product's ledger (all dates), newest first.</summary>
    Task<PagedResult<StockTransactionListItemDto>> ListProductLedgerAsync(int productId, int? warehouseId, PageRequest page, CancellationToken cancellationToken = default);

    /// <summary>Open purchase/sales/transfer quantities of a product per warehouse in scope.</summary>
    Task<ProductOpenOrdersDto> GetProductOpenOrdersAsync(int productId, CancellationToken cancellationToken = default);

    /// <summary>Users for the movement ledger's user filter.</summary>
    Task<IReadOnlyList<UserRefDto>> ListUsersAsync(CancellationToken cancellationToken = default);

    /// <summary>Active categories ("Parent / Child") for the stock filters.</summary>
    Task<IReadOnlyList<CategoryRefDto>> ListCategoriesAsync(CancellationToken cancellationToken = default);
}

public sealed record UserRefDto(Guid UserId, string FullName);

public sealed record CategoryRefDto(int CategoryId, string Name);

public sealed class InventoryQueryService(IStockFlowDbContext db, ICurrentUser user, IAuthorizationGuard guard, IBusinessClock clock) : IInventoryQueryService
{
    private const string DefaultBalanceSort = "sku,warehouseName";

    // ------------------------------------------------------------------ balances

    public async Task<PagedResult<StockBalanceListItemDto>> ListBalancesAsync(StockBalanceFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.InventoryView);
        var query = FilteredBalances(filter with { Search = filter.Search ?? page.SearchTerm });

        if (filter.GroupBy == StockGrouping.Warehouse)
            return await query.Select(ToListItem()).ToPagedResultAsync(page, DefaultBalanceSort, cancellationToken);

        var sort = string.IsNullOrWhiteSpace(page.Sort) ? "sku" : page.Sort.Replace("warehouseName", "sku", StringComparison.OrdinalIgnoreCase);
        var products = await query
            .GroupBy(v => new { v.ProductId, v.Sku, v.ProductName, v.CategoryId, v.CategoryName, v.UnitCode, v.MinimumStock, v.AverageCost })
            .Select(g => new StockBalanceListItemDto
            {
                ProductId = g.Key.ProductId,
                Sku = g.Key.Sku,
                ProductName = g.Key.ProductName,
                CategoryId = g.Key.CategoryId,
                CategoryName = g.Key.CategoryName,
                UnitCode = g.Key.UnitCode,
                OnHand = g.Sum(v => v.OnHand),
                Reserved = g.Sum(v => v.Reserved),
                Available = g.Sum(v => v.Available),
                Incoming = g.Sum(v => v.Incoming),
                MinimumStock = g.Key.MinimumStock,
                AverageCost = g.Key.AverageCost,
                Value = g.Sum(v => v.Value),
                IsLowStock = g.Max(v => v.IsLowStock ? 1 : 0) == 1,
                Shortfall = g.Sum(v => v.Shortfall),
                WarehouseCount = g.Count(),
            })
            .ToPagedResultAsync(page with { Sort = sort }, "sku", cancellationToken);

        var ids = products.Items.Select(p => p.ProductId).ToList();
        var children = (await query.Where(v => ids.Contains(v.ProductId)).Select(ToListItem()).ToListAsync(cancellationToken))
            .GroupBy(c => c.ProductId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<StockBalanceListItemDto>)g.OrderBy(c => c.WarehouseName).ToList());
        foreach (var p in products.Items) p.Warehouses = children.GetValueOrDefault(p.ProductId) ?? [];
        return products;
    }

    public async Task<StockBalanceTotalsDto> GetBalanceTotalsAsync(StockBalanceFilter filter, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.InventoryView);
        var query = FilteredBalances(filter);
        var sums = await query.GroupBy(_ => 1).Select(g => new
        {
            Rows = g.Count(),
            OnHand = g.Sum(v => v.OnHand),
            Reserved = g.Sum(v => v.Reserved),
            Available = g.Sum(v => v.Available),
            Incoming = g.Sum(v => v.Incoming),
            Value = g.Sum(v => v.Value),
        }).FirstOrDefaultAsync(cancellationToken);
        if (sums is null) return new StockBalanceTotalsDto(0, 0, 0, 0, 0, 0);
        var rows = filter.GroupBy == StockGrouping.Product ? await query.Select(v => v.ProductId).Distinct().CountAsync(cancellationToken) : sums.Rows;
        return new StockBalanceTotalsDto(rows, sums.OnHand, sums.Reserved, sums.Available, sums.Incoming, sums.Value);
    }

    public async Task<StockBalanceDto> GetBalanceAsync(int productId, int warehouseId, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.InventoryView);
        guard.RequireWarehouse(warehouseId);
        return await BalanceViews().Where(v => v.ProductId == productId && v.WarehouseId == warehouseId)
            .Select(v => new StockBalanceDto(v.ProductId, v.Sku, v.ProductName, v.UnitCode, v.WarehouseId, v.WarehouseCode, v.WarehouseName,
                v.OnHand, v.Reserved, v.Available, v.Incoming, v.MinimumStock, v.AverageCost, v.Value, v.IsLowStock, v.Shortfall,
                v.LastTransactionId, v.LastUpdatedAt))
            .FirstOrNotFoundAsync(cancellationToken);
    }

    // ------------------------------------------------------------------ low stock / in transit

    public async Task<PagedResult<LowStockItemDto>> ListLowStockAsync(LowStockFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.InventoryView);
        var balances = FilteredBalances(new StockBalanceFilter
        {
            WarehouseId = filter.WarehouseId, CategoryId = filter.CategoryId, Search = filter.Search ?? page.SearchTerm, LowStockOnly = true, HideZero = false,
        });
        var openPo =
            from po in db.PurchaseOrders
            where po.Status == PurchaseOrderStatus.Approved || po.Status == PurchaseOrderStatus.PartiallyReceived
            from i in po.Items
            where i.QuantityOrdered > i.QuantityReceived
            group i by new { i.ProductId, po.WarehouseId } into g
            select new { g.Key.ProductId, g.Key.WarehouseId, Quantity = g.Sum(i => i.QuantityOrdered - i.QuantityReceived) };

        var query =
            from v in balances
            join o in openPo on new { P = v.ProductId, W = v.WarehouseId } equals new { P = o.ProductId, W = o.WarehouseId } into os
            from o in os.DefaultIfEmpty()
            select new LowStockItemDto
            {
                ProductId = v.ProductId,
                Sku = v.Sku,
                ProductName = v.ProductName,
                CategoryName = v.CategoryName,
                UnitCode = v.UnitCode,
                WarehouseId = v.WarehouseId,
                WarehouseName = v.WarehouseName,
                OnHand = v.OnHand,
                Available = v.Available,
                MinimumStock = v.MinimumStock,
                Shortfall = v.Shortfall,
                OpenPurchaseQuantity = (decimal?)o.Quantity ?? 0m,
            };
        return await query.ToPagedResultAsync(page, "-shortfall,sku", cancellationToken);
    }

    public async Task<PagedResult<InTransitItemDto>> ListInTransitAsync(InTransitFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.InventoryView);
        foreach (var w in new[] { filter.WarehouseId, filter.SourceWarehouseId, filter.DestinationWarehouseId })
            if (w is { } id) guard.RequireWarehouse(id);

        var transfers = db.StockTransfers.AsNoTracking()
            .InScopeAny(user, t => t.SourceWarehouseId, t => t.DestinationWarehouseId)
            .Where(t => t.Status == TransferStatus.InTransit);
        if (filter.WarehouseId is { } wid) transfers = transfers.Where(t => t.SourceWarehouseId == wid || t.DestinationWarehouseId == wid);
        if (filter.SourceWarehouseId is { } sid) transfers = transfers.Where(t => t.SourceWarehouseId == sid);
        if (filter.DestinationWarehouseId is { } did) transfers = transfers.Where(t => t.DestinationWarehouseId == did);
        if (filter.OverdueOnly)
        {
            var cutoff = clock.StartOfBusinessDayUtc(clock.Today.AddDays(-InTransitItemDto.OverdueAfterDays));
            transfers = transfers.Where(t => t.DispatchedAt < cutoff);
        }

        var query =
            from t in transfers
            from i in t.Items
            where i.QuantityDispatched > 0
            select new InTransitItemDto
            {
                StockTransferId = t.StockTransferId,
                StockTransferItemId = i.StockTransferItemId,
                TransferNumber = t.TransferNumber,
                DispatchedAt = t.DispatchedAt ?? t.CreatedAt,
                SourceWarehouseId = t.SourceWarehouseId,
                SourceWarehouseName = t.SourceWarehouse!.Name,
                DestinationWarehouseId = t.DestinationWarehouseId,
                DestinationWarehouseName = t.DestinationWarehouse!.Name,
                ProductId = i.ProductId,
                Sku = i.Product!.Sku,
                ProductName = i.Product.Name,
                UnitCode = i.Product.UnitOfMeasure!.Code,
                QuantityDispatched = i.QuantityDispatched,
                UnitCost = i.UnitCost,
            };
        if (filter.ProductId is { } pid) query = query.Where(x => x.ProductId == pid);
        var search = filter.Search ?? page.SearchTerm;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            query = query.Where(x => x.TransferNumber.Contains(s) || x.Sku.Contains(s) || x.ProductName.Contains(s));
        }

        // Days in transit is derived from the dispatch time: sort by that column instead.
        var sort = page.Sort?.Trim() switch
        {
            null or "" => null,
            var s when s.Equals("daysInTransit", StringComparison.OrdinalIgnoreCase) => "-dispatchedAt",
            var s when s.Equals("-daysInTransit", StringComparison.OrdinalIgnoreCase) => "dispatchedAt",
            var s when s.TrimStart('-').Equals("isOverdue", StringComparison.OrdinalIgnoreCase) => s.StartsWith('-') ? "dispatchedAt" : "-dispatchedAt",
            var s => s,
        };
        var result = await query.ToPagedResultAsync(page with { Sort = sort }, "dispatchedAt,transferNumber", cancellationToken);
        var today = clock.Today;
        foreach (var item in result.Items)
        {
            item.DaysInTransit = Math.Max(0, today.DayNumber - clock.ToBusinessDate(item.DispatchedAt).DayNumber);
            item.IsOverdue = item.DaysInTransit > InTransitItemDto.OverdueAfterDays;
        }
        return result;
    }

    // ------------------------------------------------------------------ ledger

    public async Task<PagedResult<StockTransactionListItemDto>> ListTransactionsAsync(StockTransactionFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.InventoryView);
        if (filter.WarehouseId is { } w) guard.RequireWarehouse(w);

        var rows = db.StockTransactions.AsNoTracking().InScope(user, t => t.WarehouseId);
        if (!filter.AllDates)
        {
            var (from, to) = (filter.From, filter.To) switch
            {
                (null, null) => (new DateOnly(clock.Today.Year, clock.Today.Month, 1), clock.Today),
                var (f, t) => (f ?? DateOnly.MinValue, t ?? DateOnly.MaxValue.AddDays(-1)),
            };
            if (from > DateOnly.MinValue) { var start = clock.StartOfBusinessDayUtc(from); rows = rows.Where(t => t.TransactionDate >= start); }
            if (to < DateOnly.MaxValue.AddDays(-1)) { var end = clock.StartOfBusinessDayUtc(to.AddDays(1)); rows = rows.Where(t => t.TransactionDate < end); }
        }
        if (filter.WarehouseId is { } wid) rows = rows.Where(t => t.WarehouseId == wid);
        if (filter.ProductId is { } pid) rows = rows.Where(t => t.ProductId == pid);
        if (filter.TransactionType is { } type) rows = rows.Where(t => t.TransactionType == type);
        if (filter.UserId is { } uid) rows = rows.Where(t => t.CreatedBy == uid);
        if (filter.SourceType is { } st) rows = rows.Where(t => t.SourceType == st);
        if (filter.SourceId is { } sid) rows = rows.Where(t => t.SourceId == sid);

        var query = rows.Select(t => new StockTransactionListItemDto
        {
            StockTransactionId = t.StockTransactionId,
            TransactionDate = t.TransactionDate,
            SourceType = t.SourceType,
            SourceId = t.SourceId,
            DocumentNumber =
                t.SourceType == PostingSourceType.GoodsReceipt ? db.GoodsReceipts.Where(g => g.GoodsReceiptId == t.SourceId).Select(g => g.GrnNumber).FirstOrDefault()
                : t.SourceType == PostingSourceType.SalesDispatch ? db.SalesDispatches.Where(d => d.SalesDispatchId == t.SourceId).Select(d => d.DispatchNumber).FirstOrDefault()
                : t.SourceType == PostingSourceType.StockAdjustment ? db.StockAdjustments.Where(a => a.StockAdjustmentId == t.SourceId).Select(a => a.AdjustmentNumber).FirstOrDefault()
                : db.StockTransfers.Where(x => x.StockTransferId == t.SourceId).Select(x => x.TransferNumber).FirstOrDefault(),
            TransactionType = t.TransactionType,
            ProductId = t.ProductId,
            Sku = t.Product!.Sku,
            ProductName = t.Product.Name,
            UnitCode = t.Product.UnitOfMeasure!.Code,
            WarehouseId = t.WarehouseId,
            WarehouseName = t.Warehouse!.Name,
            Quantity = t.Quantity,
            QuantityIn = t.Quantity > 0 ? t.Quantity : 0m,
            QuantityOut = t.Quantity < 0 ? -t.Quantity : 0m,
            BalanceAfter = t.BalanceAfter,
            UnitCost = t.UnitCost,
            UserId = t.CreatedBy,
            UserName = db.Users.Where(u => u.Id == t.CreatedBy).Select(u => u.FullName).FirstOrDefault(),
            ReversesTransactionId = t.ReversesTransactionId,
            IsReversal = t.ReversesTransactionId != null,
        });
        var search = filter.Search ?? page.SearchTerm;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            query = query.Where(x => x.Sku.Contains(s) || x.ProductName.Contains(s) || (x.DocumentNumber != null && x.DocumentNumber.Contains(s)));
        }
        return await query.ToPagedResultAsync(page, "-transactionDate,-stockTransactionId", cancellationToken);
    }

    public async Task<StockTransactionDto> GetTransactionAsync(long stockTransactionId, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.InventoryView);
        var row = await db.StockTransactions.AsNoTracking()
            .Where(t => t.StockTransactionId == stockTransactionId)
            .Select(t => new
            {
                t.StockTransactionId, t.StockPostingId, t.TransactionDate, t.SourceType, t.SourceId, t.SourceLineId, t.TransactionType,
                t.ProductId, t.Product!.Sku, ProductName = t.Product.Name, UnitCode = t.Product.UnitOfMeasure!.Code,
                t.WarehouseId, WarehouseName = t.Warehouse!.Name, t.Quantity, t.BalanceAfter, t.UnitCost, t.CreatedBy, t.ReversesTransactionId,
                UserName = db.Users.Where(u => u.Id == t.CreatedBy).Select(u => u.FullName).FirstOrDefault(),
                ReversedBy = db.StockTransactions.Where(r => r.ReversesTransactionId == t.StockTransactionId).Select(r => (long?)r.StockTransactionId).FirstOrDefault(),
            })
            .FirstOrNotFoundAsync(cancellationToken);
        guard.RequireWarehouse(row.WarehouseId);
        var number = await DocumentNumberAsync(row.SourceType, row.SourceId, cancellationToken);
        return new StockTransactionDto(row.StockTransactionId, row.StockPostingId, row.TransactionDate, row.SourceType, row.SourceId, row.SourceLineId,
            number, row.TransactionType, row.ProductId, row.Sku, row.ProductName, row.UnitCode, row.WarehouseId, row.WarehouseName,
            row.Quantity, row.BalanceAfter, row.UnitCost, row.CreatedBy, row.UserName, row.ReversesTransactionId, row.ReversedBy);
    }

    // ------------------------------------------------------------------ product detail

    public async Task<ProductStockDto> GetProductStockAsync(int productId, CancellationToken cancellationToken = default)
    {
        guard.RequireAny(Permissions.InventoryView, Permissions.MasterDataView);
        var product = await db.Products.AsNoTracking().Where(p => p.ProductId == productId)
            .Select(p => new { p.ProductId, p.Sku, p.Name, Unit = p.UnitOfMeasure!.Code, p.AverageCost, p.MinimumStock })
            .FirstOrNotFoundAsync(cancellationToken);
        var balances = await db.InventoryBalances.AsNoTracking().Where(b => b.ProductId == productId).InScope(user, b => b.WarehouseId)
            .Select(b => new { b.WarehouseId, b.QuantityOnHand, b.QuantityReserved })
            .ToDictionaryAsync(b => b.WarehouseId, cancellationToken);
        var incoming = await (
                from t in db.StockTransfers
                where t.Status == TransferStatus.InTransit
                from i in t.Items
                where i.ProductId == productId
                group i by t.DestinationWarehouseId into g
                select new { WarehouseId = g.Key, Quantity = g.Sum(i => i.QuantityDispatched) })
            .ToDictionaryAsync(x => x.WarehouseId, x => x.Quantity, cancellationToken);
        var warehouses = await db.Warehouses.AsNoTracking().InScope(user, w => w.WarehouseId)
            .Select(w => new { w.WarehouseId, w.Code, w.Name, w.IsActive })
            .ToListAsync(cancellationToken);

        var rows = warehouses
            .Where(w => w.IsActive || balances.ContainsKey(w.WarehouseId) || incoming.ContainsKey(w.WarehouseId))
            .Select(w =>
            {
                var has = balances.TryGetValue(w.WarehouseId, out var b);
                var onHand = b?.QuantityOnHand ?? 0;
                var reserved = b?.QuantityReserved ?? 0;
                var available = onHand - reserved;
                var low = has && StockRules.IsLowStock(product.MinimumStock, available);
                return new ProductWarehouseStockDto(w.WarehouseId, w.Code, w.Name, has, onHand, reserved, available,
                    incoming.GetValueOrDefault(w.WarehouseId), product.MinimumStock, low,
                    low ? StockRules.Shortfall(product.MinimumStock, available) : 0, onHand * product.AverageCost);
            })
            .OrderBy(r => r.WarehouseName)
            .ToList();
        return new ProductStockDto(product.ProductId, product.Sku, product.Name, product.Unit, product.AverageCost, product.MinimumStock, rows,
            rows.Sum(r => r.OnHand), rows.Sum(r => r.Reserved), rows.Sum(r => r.Available), rows.Sum(r => r.IncomingInTransit), rows.Sum(r => r.Value));
    }

    public Task<PagedResult<StockTransactionListItemDto>> ListProductLedgerAsync(int productId, int? warehouseId, PageRequest page, CancellationToken cancellationToken = default) =>
        ListTransactionsAsync(new StockTransactionFilter { ProductId = productId, WarehouseId = warehouseId, AllDates = true }, page, cancellationToken);

    public async Task<ProductOpenOrdersDto> GetProductOpenOrdersAsync(int productId, CancellationToken cancellationToken = default)
    {
        guard.RequireAny(Permissions.InventoryView, Permissions.MasterDataView);
        var purchase = await (
                from po in db.PurchaseOrders.InScope(user, p => p.WarehouseId)
                where po.Status == PurchaseOrderStatus.Approved || po.Status == PurchaseOrderStatus.PartiallyReceived
                from i in po.Items
                where i.ProductId == productId && i.QuantityOrdered > i.QuantityReceived
                group i by po.WarehouseId into g
                select new { WarehouseId = g.Key, Quantity = g.Sum(i => i.QuantityOrdered - i.QuantityReceived) })
            .ToDictionaryAsync(x => x.WarehouseId, x => x.Quantity, cancellationToken);
        var sales = await (
                from so in db.SalesOrders.InScope(user, s => s.WarehouseId)
                where so.Status == SalesOrderStatus.Confirmed || so.Status == SalesOrderStatus.PartiallyDispatched
                from i in so.Items
                where i.ProductId == productId
                group i by so.WarehouseId into g
                select new { WarehouseId = g.Key, Open = g.Sum(i => i.QuantityOrdered - i.QuantityDispatched), Reserved = g.Sum(i => i.QuantityReserved) })
            .ToDictionaryAsync(x => x.WarehouseId, cancellationToken);
        var transfers = await (
                from t in db.StockTransfers
                where t.Status == TransferStatus.InTransit
                from i in t.Items
                where i.ProductId == productId
                select new { t.SourceWarehouseId, t.DestinationWarehouseId, i.QuantityDispatched })
            .ToListAsync(cancellationToken);
        var warehouses = await db.Warehouses.AsNoTracking().InScope(user, w => w.WarehouseId)
            .OrderBy(w => w.Name).Select(w => new { w.WarehouseId, w.Name }).ToListAsync(cancellationToken);

        var rows = warehouses.Select(w => new ProductOpenOrdersRowDto(w.WarehouseId, w.Name,
                purchase.GetValueOrDefault(w.WarehouseId),
                sales.TryGetValue(w.WarehouseId, out var s) ? s.Open : 0,
                s?.Reserved ?? 0,
                transfers.Where(t => t.DestinationWarehouseId == w.WarehouseId).Sum(t => t.QuantityDispatched),
                transfers.Where(t => t.SourceWarehouseId == w.WarehouseId).Sum(t => t.QuantityDispatched)))
            .Where(r => r.OpenPurchaseQuantity != 0 || r.OpenSalesQuantity != 0 || r.ReservedOnSalesOrders != 0 || r.InTransitIncoming != 0 || r.InTransitOutgoing != 0)
            .ToList();
        return new ProductOpenOrdersDto(productId, rows);
    }

    public async Task<IReadOnlyList<UserRefDto>> ListUsersAsync(CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.InventoryView);
        return await db.Users.AsNoTracking().OrderBy(u => u.FullName).Select(u => new UserRefDto(u.Id, u.FullName)).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<CategoryRefDto>> ListCategoriesAsync(CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.InventoryView);
        var rows = await db.Categories.AsNoTracking().Where(c => c.IsActive)
            .Select(c => new { c.CategoryId, c.Name, Parent = c.ParentCategory != null ? c.ParentCategory.Name : null })
            .ToListAsync(cancellationToken);
        return rows.Select(c => new CategoryRefDto(c.CategoryId, c.Parent is null ? c.Name : $"{c.Parent} / {c.Name}"))
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // ------------------------------------------------------------------ shared queries

    /// <summary>Balance rows in scope with product data, incoming in-transit quantity (LEFT JOIN, BR-INV-11) and low-stock flags.</summary>
    internal IQueryable<BalanceView> BalanceViews()
    {
        var incoming =
            from t in db.StockTransfers
            where t.Status == TransferStatus.InTransit
            from i in t.Items
            group i by new { i.ProductId, t.DestinationWarehouseId } into g
            select new { g.Key.ProductId, WarehouseId = g.Key.DestinationWarehouseId, Quantity = g.Sum(i => i.QuantityDispatched) };

        return
            from b in db.InventoryBalances.AsNoTracking().InScope(user, b => b.WarehouseId)
            join inc in incoming on new { P = b.ProductId, W = b.WarehouseId } equals new { P = inc.ProductId, W = inc.WarehouseId } into incs
            from inc in incs.DefaultIfEmpty()
            select new BalanceView
            {
                ProductId = b.ProductId,
                Sku = b.Product!.Sku,
                ProductName = b.Product.Name,
                Barcode = b.Product.Barcode,
                CategoryId = b.Product.CategoryId,
                ParentCategoryId = b.Product.Category!.ParentCategoryId,
                CategoryName = b.Product.Category.Name,
                UnitCode = b.Product.UnitOfMeasure!.Code,
                WarehouseId = b.WarehouseId,
                WarehouseCode = b.Warehouse!.Code,
                WarehouseName = b.Warehouse.Name,
                OnHand = b.QuantityOnHand,
                Reserved = b.QuantityReserved,
                Available = b.QuantityOnHand - b.QuantityReserved,
                Incoming = (decimal?)inc.Quantity ?? 0m,
                MinimumStock = b.Product.MinimumStock,
                AverageCost = b.Product.AverageCost,
                Value = b.QuantityOnHand * b.Product.AverageCost,
                IsLowStock = b.Product.MinimumStock > 0 && b.QuantityOnHand - b.QuantityReserved < b.Product.MinimumStock,
                Shortfall = b.Product.MinimumStock > 0 && b.QuantityOnHand - b.QuantityReserved < b.Product.MinimumStock
                    ? b.Product.MinimumStock - (b.QuantityOnHand - b.QuantityReserved) : 0m,
                LastTransactionId = b.LastTransactionId,
                LastUpdatedAt = b.LastUpdatedAt,
            };
    }

    private IQueryable<BalanceView> FilteredBalances(StockBalanceFilter filter)
    {
        if (filter.WarehouseId is { } w) guard.RequireWarehouse(w);
        var query = BalanceViews();
        if (filter.WarehouseId is { } wid) query = query.Where(v => v.WarehouseId == wid);
        if (filter.CategoryId is { } cid) query = query.Where(v => v.CategoryId == cid || v.ParentCategoryId == cid);
        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var s = filter.Search.Trim();
            query = query.Where(v => v.Sku.Contains(s) || v.ProductName.Contains(s) || v.Barcode == s);
        }
        if (filter.LowStockOnly) query = query.Where(v => v.IsLowStock);
        if (filter.HideZero) query = query.Where(v => v.OnHand != 0 || v.Incoming != 0);
        return query;
    }

    private static System.Linq.Expressions.Expression<Func<BalanceView, StockBalanceListItemDto>> ToListItem() => v => new StockBalanceListItemDto
    {
        ProductId = v.ProductId,
        Sku = v.Sku,
        ProductName = v.ProductName,
        CategoryId = v.CategoryId,
        CategoryName = v.CategoryName,
        UnitCode = v.UnitCode,
        WarehouseId = v.WarehouseId,
        WarehouseCode = v.WarehouseCode,
        WarehouseName = v.WarehouseName,
        OnHand = v.OnHand,
        Reserved = v.Reserved,
        Available = v.Available,
        Incoming = v.Incoming,
        MinimumStock = v.MinimumStock,
        AverageCost = v.AverageCost,
        Value = v.Value,
        IsLowStock = v.IsLowStock,
        Shortfall = v.Shortfall,
        WarehouseCount = 1,
    };

    private async Task<string?> DocumentNumberAsync(PostingSourceType type, int id, CancellationToken ct) => type switch
    {
        PostingSourceType.GoodsReceipt => await db.GoodsReceipts.Where(g => g.GoodsReceiptId == id).Select(g => g.GrnNumber).FirstOrDefaultAsync(ct),
        PostingSourceType.SalesDispatch => await db.SalesDispatches.Where(d => d.SalesDispatchId == id).Select(d => d.DispatchNumber).FirstOrDefaultAsync(ct),
        PostingSourceType.StockAdjustment => await db.StockAdjustments.Where(a => a.StockAdjustmentId == id).Select(a => a.AdjustmentNumber).FirstOrDefaultAsync(ct),
        _ => await db.StockTransfers.Where(t => t.StockTransferId == id).Select(t => t.TransferNumber).FirstOrDefaultAsync(ct),
    };
}

/// <summary>Projection of a balance row used by the inventory queries (EF-translatable member-init type).</summary>
internal sealed class BalanceView
{
    public int ProductId { get; set; }
    public string Sku { get; set; } = "";
    public string ProductName { get; set; } = "";
    public string? Barcode { get; set; }
    public int CategoryId { get; set; }
    public int? ParentCategoryId { get; set; }
    public string CategoryName { get; set; } = "";
    public string UnitCode { get; set; } = "";
    public int WarehouseId { get; set; }
    public string WarehouseCode { get; set; } = "";
    public string WarehouseName { get; set; } = "";
    public decimal OnHand { get; set; }
    public decimal Reserved { get; set; }
    public decimal Available { get; set; }
    public decimal Incoming { get; set; }
    public decimal MinimumStock { get; set; }
    public decimal AverageCost { get; set; }
    public decimal Value { get; set; }
    public bool IsLowStock { get; set; }
    public decimal Shortfall { get; set; }
    public long? LastTransactionId { get; set; }
    public DateTime LastUpdatedAt { get; set; }
}

/// <summary>Pure stock rules shared by queries and UI (BR-INV-10).</summary>
public static class StockRules
{
    public static bool IsLowStock(decimal minimumStock, decimal available) => minimumStock > 0 && available < minimumStock;

    public static decimal Shortfall(decimal minimumStock, decimal available) => IsLowStock(minimumStock, available) ? minimumStock - available : 0;
}
