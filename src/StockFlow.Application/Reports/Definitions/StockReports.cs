using Microsoft.EntityFrameworkCore;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Inventory;

namespace StockFlow.Application.Reports.Definitions;

/// <summary>Product filter helpers shared by the stock reports.</summary>
internal static class ReportQueries
{
    /// <summary>Category filter including its sub-categories (two levels, BR-MD-04).</summary>
    public static IQueryable<InventoryBalance> ForCategory(this IQueryable<InventoryBalance> q, int? categoryId) =>
        categoryId is { } c ? q.Where(b => b.Product!.CategoryId == c || b.Product.Category!.ParentCategoryId == c) : q;

    public static IQueryable<StockTransaction> ForCategory(this IQueryable<StockTransaction> q, int? categoryId) =>
        categoryId is { } c ? q.Where(t => t.Product!.CategoryId == c || t.Product.Category!.ParentCategoryId == c) : q;

    public static string CategoryLabel(string name, string? parent) => parent is null ? name : $"{parent} › {name}";

    public static string TypeLabel(TransactionType type) => type switch
    {
        TransactionType.OpeningStock => "Opening stock",
        TransactionType.PurchaseReceipt => "Purchase receipt",
        TransactionType.SalesDispatch => "Sales dispatch",
        TransactionType.AdjustmentIncrease => "Adjustment increase",
        TransactionType.AdjustmentDecrease => "Adjustment decrease",
        TransactionType.TransferOut => "Transfer out",
        TransactionType.TransferIn => "Transfer in",
        TransactionType.CustomerReturn => "Customer return",
        TransactionType.SupplierReturn => "Supplier return",
        _ => type.ToString(),
    };
}

/// <summary>R01 Stock on hand.</summary>
public sealed class StockOnHandReport : ReportBase
{
    public override string Code => "R01";
    public override string Name => "Stock on hand";
    public override string Description => "How much of each product is on hand, reserved, available and on its way to each warehouse?";
    public override ReportGroup Group => ReportGroup.Stock;

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        new("sku", "SKU"), new("product", "Product"), new("warehouse", "Warehouse"), new("unit", "Unit"),
        new("onHand", "On hand", ReportColumnType.Quantity), new("reserved", "Reserved", ReportColumnType.Quantity),
        new("available", "Available", ReportColumnType.Quantity), new("inTransit", "In transit (incoming)", ReportColumnType.Quantity),
        new("minimum", "Minimum", ReportColumnType.Quantity),
    ];

    public override IReadOnlyList<ReportFilterDefinition> Filters =>
        [CategoryFilter, ProductFilter, new("activeOnly", "Active only", ReportFilterKind.Bool, DefaultValue: "true")];

    private sealed record Line(int ProductId, int WarehouseId, string Sku, string Product, string Warehouse, string Unit, decimal OnHand, decimal Reserved, decimal Minimum);

    public override async Task<IReadOnlyList<ReportRow>> RunAsync(ReportContext ctx, ReportFilter filter, int maxRows, CancellationToken ct)
    {
        var activeOnly = filter.GetBool("activeOnly") ?? true;
        var productId = filter.GetInt("productId");
        var categoryId = filter.GetInt("categoryId");

        var balances = ctx.InWarehouse(ctx.Db.InventoryBalances.AsNoTracking(), filter, b => b.WarehouseId).ForCategory(categoryId);
        if (productId is { } p) balances = balances.Where(b => b.ProductId == p);
        if (activeOnly) balances = balances.Where(b => b.Product!.IsActive && b.Warehouse!.IsActive);
        var lines = await balances
            .Select(b => new Line(b.ProductId, b.WarehouseId, b.Product!.Sku, b.Product.Name, b.Warehouse!.Name, b.Product.UnitOfMeasure!.Code,
                b.QuantityOnHand, b.QuantityReserved, b.Product.MinimumStock))
            .ToListAsync(ct);

        // In transit (BR-INV-11): dispatched quantity on transfers In Transit, shown at the destination.
        var transit = ctx.InWarehouse(
            from i in ctx.Db.StockTransferItems.AsNoTracking()
            join t in ctx.Db.StockTransfers.AsNoTracking() on i.StockTransferId equals t.StockTransferId
            where t.Status == TransferStatus.InTransit
            select new { i.ProductId, WarehouseId = t.DestinationWarehouseId, i.QuantityDispatched, i.Product },
            filter, x => x.WarehouseId);
        if (productId is { } tp) transit = transit.Where(x => x.ProductId == tp);
        if (categoryId is { } c) transit = transit.Where(x => x.Product!.CategoryId == c || x.Product.Category!.ParentCategoryId == c);
        if (activeOnly) transit = transit.Where(x => x.Product!.IsActive);
        var incoming = await transit.GroupBy(x => new { x.ProductId, x.WarehouseId })
            .Select(g => new { g.Key.ProductId, g.Key.WarehouseId, Qty = g.Sum(x => x.QuantityDispatched) }).ToListAsync(ct);

        var byKey = lines.ToDictionary(l => (l.ProductId, l.WarehouseId));
        var missing = incoming.Where(i => !byKey.ContainsKey((i.ProductId, i.WarehouseId))).ToList();
        if (missing.Count > 0)
        {
            var pids = missing.Select(m => m.ProductId).Distinct().ToList();
            var wids = missing.Select(m => m.WarehouseId).Distinct().ToList();
            var products = await ctx.Db.Products.AsNoTracking().Where(x => pids.Contains(x.ProductId))
                .Select(x => new { x.ProductId, x.Sku, x.Name, Unit = x.UnitOfMeasure!.Code, x.MinimumStock }).ToDictionaryAsync(x => x.ProductId, ct);
            var warehouses = await ctx.Db.Warehouses.AsNoTracking().Where(w => wids.Contains(w.WarehouseId)).ToDictionaryAsync(w => w.WarehouseId, w => w.Name, ct);
            foreach (var m in missing)
            {
                var pr = products[m.ProductId];
                byKey[(m.ProductId, m.WarehouseId)] = new Line(m.ProductId, m.WarehouseId, pr.Sku, pr.Name, warehouses[m.WarehouseId], pr.Unit, 0, 0, pr.MinimumStock);
            }
        }
        var incomingByKey = incoming.ToDictionary(i => (i.ProductId, i.WarehouseId), i => i.Qty);
        return byKey.Values.OrderBy(l => l.Sku, StringComparer.Ordinal).ThenBy(l => l.Warehouse).Take(maxRows)
            .Select(l => new ReportRow([l.Sku, l.Product, l.Warehouse, l.Unit, l.OnHand, l.Reserved, l.OnHand - l.Reserved,
                incomingByKey.GetValueOrDefault((l.ProductId, l.WarehouseId)), l.Minimum]))
            .ToList();
    }
}

/// <summary>R02 Stock valuation (BR-COST-06), subtotals by warehouse and category.</summary>
public sealed class StockValuationReport : ReportBase
{
    public override string Code => "R02";
    public override string Name => "Stock valuation";
    public override string Description => "What is the stock worth at moving average cost, by warehouse and category?";
    public override ReportGroup Group => ReportGroup.Stock;

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        new("warehouse", "Warehouse"), new("category", "Category"), new("sku", "SKU"), new("product", "Product"),
        new("onHand", "On hand", ReportColumnType.Quantity), new("averageCost", "Average cost", ReportColumnType.Price),
        new("value", "Value", ReportColumnType.Money),
    ];

    public override IReadOnlyList<ReportFilterDefinition> Filters => [CategoryFilter];

    public override IReadOnlyList<string> TotalColumns => ["value"];

    public override async Task<IReadOnlyList<ReportRow>> RunAsync(ReportContext ctx, ReportFilter filter, int maxRows, CancellationToken ct)
    {
        var lines = await ctx.InWarehouse(ctx.Db.InventoryBalances.AsNoTracking(), filter, b => b.WarehouseId)
            .ForCategory(filter.GetInt("categoryId"))
            .Where(b => b.QuantityOnHand != 0)
            .Select(b => new
            {
                Warehouse = b.Warehouse!.Name, Category = b.Product!.Category!.Name, Parent = b.Product.Category.ParentCategory != null ? b.Product.Category.ParentCategory.Name : null,
                b.Product.Sku, Product = b.Product.Name, b.QuantityOnHand, b.Product.AverageCost,
            })
            .OrderBy(x => x.Warehouse).ThenBy(x => x.Parent ?? x.Category).ThenBy(x => x.Category).ThenBy(x => x.Sku)
            .Take(maxRows)
            .ToListAsync(ct);

        var rows = new List<ReportRow>();
        foreach (var warehouse in lines.GroupBy(l => l.Warehouse))
        {
            foreach (var category in warehouse.GroupBy(l => ReportQueries.CategoryLabel(l.Category, l.Parent)))
            {
                decimal subtotal = 0;
                foreach (var l in category)
                {
                    var value = Math.Round(l.QuantityOnHand * l.AverageCost, 2, MidpointRounding.AwayFromZero);
                    subtotal += value;
                    rows.Add(new ReportRow([l.Warehouse, category.Key, l.Sku, l.Product, l.QuantityOnHand, l.AverageCost, value]));
                }
                rows.Add(new ReportRow([warehouse.Key, category.Key, $"Subtotal {category.Key}", null, null, null, subtotal], ReportRowKind.Subtotal));
            }
            var warehouseTotal = warehouse.Sum(l => Math.Round(l.QuantityOnHand * l.AverageCost, 2, MidpointRounding.AwayFromZero));
            rows.Add(new ReportRow([warehouse.Key, null, $"Subtotal {warehouse.Key}", null, null, null, warehouseTotal], ReportRowKind.Subtotal));
        }
        return rows;
    }
}

/// <summary>R03 Low stock (BR-INV-10): minimum &gt; 0 and available &lt; minimum, per warehouse.</summary>
public sealed class LowStockReport : ReportBase
{
    public override string Code => "R03";
    public override string Name => "Low stock";
    public override string Description => "Which products are below their minimum, and how much is already on order?";
    public override ReportGroup Group => ReportGroup.Stock;

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        new("sku", "SKU"), new("product", "Product"), new("warehouse", "Warehouse"),
        new("available", "Available", ReportColumnType.Quantity), new("minimum", "Minimum", ReportColumnType.Quantity),
        new("shortfall", "Shortfall", ReportColumnType.Quantity), new("openPoQuantity", "Open PO quantity", ReportColumnType.Quantity),
    ];

    public override IReadOnlyList<ReportFilterDefinition> Filters => [CategoryFilter];

    /// <summary>POs still expected to deliver (Submitted, Approved, Partially Received).</summary>
    public static readonly PurchaseOrderStatus[] OpenPoStatuses =
        [PurchaseOrderStatus.Submitted, PurchaseOrderStatus.Approved, PurchaseOrderStatus.PartiallyReceived];

    public override async Task<IReadOnlyList<ReportRow>> RunAsync(ReportContext ctx, ReportFilter filter, int maxRows, CancellationToken ct)
    {
        var db = ctx.Db;
        var statuses = OpenPoStatuses;
        var lines = await LowStock(ctx, filter).ForCategory(filter.GetInt("categoryId"))
            .Select(b => new
            {
                b.Product!.Sku, Product = b.Product.Name, Warehouse = b.Warehouse!.Name,
                Available = b.QuantityOnHand - b.QuantityReserved, b.Product.MinimumStock,
                OpenPo = db.PurchaseOrderItems
                    .Where(i => i.ProductId == b.ProductId && db.PurchaseOrders.Any(p => p.PurchaseOrderId == i.PurchaseOrderId
                        && p.WarehouseId == b.WarehouseId && statuses.Contains(p.Status)))
                    .Sum(i => (decimal?)(i.QuantityOrdered - i.QuantityReceived)) ?? 0m,
            })
            .OrderBy(x => x.Sku).ThenBy(x => x.Warehouse).Take(maxRows).ToListAsync(ct);
        return lines.Select(l => new ReportRow([l.Sku, l.Product, l.Warehouse, l.Available, l.MinimumStock, l.MinimumStock - l.Available, l.OpenPo])).ToList();
    }

    /// <summary>Low-stock pairs in scope (shared with the dashboard and the digest).</summary>
    public static IQueryable<InventoryBalance> LowStock(ReportContext ctx, ReportFilter filter) =>
        ctx.InWarehouse(ctx.Db.InventoryBalances.AsNoTracking(), filter, b => b.WarehouseId)
            .Where(b => b.Product!.IsActive && b.Warehouse!.IsActive && b.Product.MinimumStock > 0
                        && b.QuantityOnHand - b.QuantityReserved < b.Product.MinimumStock);
}

/// <summary>R04 Stock movement ledger.</summary>
public sealed class MovementLedgerReport : ReportBase
{
    public override string Code => "R04";
    public override string Name => "Stock movement ledger";
    public override string Description => "Every stock movement, in order, with the balance after each one.";
    public override ReportGroup Group => ReportGroup.Stock;
    public override bool Dated => true;

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        new("dateTime", "Date/time", ReportColumnType.DateTime), new("document", "Document number"), new("type", "Type"),
        new("sku", "SKU"), new("warehouse", "Warehouse"), new("in", "In", ReportColumnType.Quantity), new("out", "Out", ReportColumnType.Quantity),
        new("balanceAfter", "Balance after", ReportColumnType.Quantity), new("unitCost", "Unit cost", ReportColumnType.Price), new("user", "User"),
    ];

    public override IReadOnlyList<ReportFilterDefinition> Filters =>
    [
        ProductFilter,
        new("transactionType", "Transaction type", ReportFilterKind.Select,
            Enum.GetValues<TransactionType>().Select(t => new ReportFilterOption(t.ToString(), ReportQueries.TypeLabel(t))).ToList()),
        new("userId", "User", ReportFilterKind.User),
    ];

    public override async Task<IReadOnlyList<ReportRow>> RunAsync(ReportContext ctx, ReportFilter filter, int maxRows, CancellationToken ct)
    {
        var (start, end) = ctx.Range(filter);
        var q = ctx.InWarehouse(ctx.Db.StockTransactions.AsNoTracking(), filter, t => t.WarehouseId);
        if (start is { } s) q = q.Where(t => t.TransactionDate >= s);
        if (end is { } e) q = q.Where(t => t.TransactionDate < e);
        if (filter.GetInt("productId") is { } p) q = q.Where(t => t.ProductId == p);
        if (filter.GetEnum<TransactionType>("transactionType") is { } type) q = q.Where(t => t.TransactionType == type);
        if (filter.GetGuid("userId") is { } u) q = q.Where(t => t.StockPosting!.PostedBy == u);
        var rows = await q.OrderBy(t => t.TransactionDate).ThenBy(t => t.StockTransactionId).Take(maxRows)
            .Select(t => new
            {
                t.TransactionDate, t.TransactionType, t.SourceType, t.SourceId, t.Product!.Sku, Warehouse = t.Warehouse!.Name, t.Quantity,
                t.BalanceAfter, t.UnitCost, t.StockPosting!.PostedBy,
            })
            .ToListAsync(ct);
        var numbers = await DocumentNumbers.ResolveAsync(ctx.Db, rows.Select(r => (r.SourceType, r.SourceId)), ct);
        var users = await ctx.UserNamesAsync(rows.Select(r => (Guid?)r.PostedBy), ct);
        return rows.Select(r => new ReportRow([
            r.TransactionDate, numbers.GetValueOrDefault((r.SourceType, r.SourceId)), ReportQueries.TypeLabel(r.TransactionType), r.Sku, r.Warehouse,
            r.Quantity > 0 ? r.Quantity : null, r.Quantity < 0 ? -r.Quantity : null, r.BalanceAfter, r.UnitCost, users.GetValueOrDefault(r.PostedBy),
        ])).ToList();
    }
}

/// <summary>
/// R05 Product movement summary: opening = ledger sum before the start date; closing = opening + movements in the
/// range (BR-INV-08). "In" columns are signed sums of inbound types, "out" columns are the negated sums of outbound
/// types, so reversals net out and closing always reconciles to the ledger.
/// </summary>
public sealed class MovementSummaryReport : ReportBase
{
    public override string Code => "R05";
    public override string Name => "Product movement summary";
    public override string Description => "For each product and warehouse: opening, ins and outs by kind, and closing for a period.";
    public override ReportGroup Group => ReportGroup.Stock;
    public override bool Dated => true;

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        new("sku", "SKU"), new("product", "Product"), new("warehouse", "Warehouse"),
        new("opening", "Opening", ReportColumnType.Quantity), new("purchasesIn", "Purchases in", ReportColumnType.Quantity),
        new("transfersIn", "Transfers in", ReportColumnType.Quantity), new("adjustmentsIn", "Adjustments in", ReportColumnType.Quantity),
        new("dispatchesOut", "Dispatches out", ReportColumnType.Quantity), new("transfersOut", "Transfers out", ReportColumnType.Quantity),
        new("adjustmentsOut", "Adjustments out", ReportColumnType.Quantity), new("closing", "Closing", ReportColumnType.Quantity),
    ];

    public override IReadOnlyList<ReportFilterDefinition> Filters => [CategoryFilter, ProductFilter];

    public override async Task<IReadOnlyList<ReportRow>> RunAsync(ReportContext ctx, ReportFilter filter, int maxRows, CancellationToken ct)
    {
        var (start, end) = ctx.Range(filter);
        var tx = ctx.InWarehouse(ctx.Db.StockTransactions.AsNoTracking(), filter, t => t.WarehouseId).ForCategory(filter.GetInt("categoryId"));
        if (filter.GetInt("productId") is { } p) tx = tx.Where(t => t.ProductId == p);
        if (end is { } e) tx = tx.Where(t => t.TransactionDate < e);

        var opening = start is { } s
            ? await tx.Where(t => t.TransactionDate < s).GroupBy(t => new { t.ProductId, t.WarehouseId })
                .Select(g => new { g.Key.ProductId, g.Key.WarehouseId, Qty = g.Sum(t => t.Quantity) }).ToListAsync(ct)
            : [];
        var inRange = start is { } s2 ? tx.Where(t => t.TransactionDate >= s2) : tx;
        var moves = await inRange.GroupBy(t => new { t.ProductId, t.WarehouseId, t.TransactionType })
            .Select(g => new { g.Key.ProductId, g.Key.WarehouseId, g.Key.TransactionType, Qty = g.Sum(t => t.Quantity) }).ToListAsync(ct);

        var keys = opening.Select(o => (o.ProductId, o.WarehouseId)).Concat(moves.Select(m => (m.ProductId, m.WarehouseId))).Distinct().ToList();
        var pids = keys.Select(k => k.ProductId).Distinct().ToList();
        var wids = keys.Select(k => k.WarehouseId).Distinct().ToList();
        var products = await ctx.Db.Products.AsNoTracking().Where(x => pids.Contains(x.ProductId)).ToDictionaryAsync(x => x.ProductId, x => new { x.Sku, x.Name }, ct);
        var warehouses = await ctx.Db.Warehouses.AsNoTracking().Where(w => wids.Contains(w.WarehouseId)).ToDictionaryAsync(w => w.WarehouseId, w => w.Name, ct);

        decimal Sum(int pid, int wid, params TransactionType[] types) =>
            moves.Where(m => m.ProductId == pid && m.WarehouseId == wid && types.Contains(m.TransactionType)).Sum(m => m.Qty);

        return keys
            .Select(k =>
            {
                var open = opening.FirstOrDefault(o => o.ProductId == k.ProductId && o.WarehouseId == k.WarehouseId)?.Qty ?? 0m;
                var purchases = Sum(k.ProductId, k.WarehouseId, TransactionType.PurchaseReceipt);
                var transfersIn = Sum(k.ProductId, k.WarehouseId, TransactionType.TransferIn);
                var adjustmentsIn = Sum(k.ProductId, k.WarehouseId, TransactionType.OpeningStock, TransactionType.AdjustmentIncrease, TransactionType.CustomerReturn);
                var dispatches = -Sum(k.ProductId, k.WarehouseId, TransactionType.SalesDispatch);
                var transfersOut = -Sum(k.ProductId, k.WarehouseId, TransactionType.TransferOut);
                var adjustmentsOut = -Sum(k.ProductId, k.WarehouseId, TransactionType.AdjustmentDecrease, TransactionType.SupplierReturn);
                var closing = open + purchases + transfersIn + adjustmentsIn - dispatches - transfersOut - adjustmentsOut;
                var product = products[k.ProductId];
                return new { product.Sku, Product = product.Name, Warehouse = warehouses[k.WarehouseId], Values = new object?[]
                {
                    product.Sku, product.Name, warehouses[k.WarehouseId], open, purchases, transfersIn, adjustmentsIn, dispatches, transfersOut, adjustmentsOut, closing,
                } };
            })
            .OrderBy(x => x.Sku, StringComparer.Ordinal).ThenBy(x => x.Warehouse).Take(maxRows)
            .Select(x => new ReportRow(x.Values))
            .ToList();
    }
}

/// <summary>Document numbers for ledger rows (source type + id → GRN/DSP/ADJ/TRF number).</summary>
public static class DocumentNumbers
{
    public static async Task<Dictionary<(PostingSourceType, int), string>> ResolveAsync(
        Abstractions.IStockFlowDbContext db, IEnumerable<(PostingSourceType Type, int Id)> sources, CancellationToken ct)
    {
        var list = sources.Distinct().ToList();
        var result = new Dictionary<(PostingSourceType, int), string>();
        var grn = list.Where(s => s.Type == PostingSourceType.GoodsReceipt).Select(s => s.Id).ToList();
        var dsp = list.Where(s => s.Type == PostingSourceType.SalesDispatch).Select(s => s.Id).ToList();
        var adj = list.Where(s => s.Type == PostingSourceType.StockAdjustment).Select(s => s.Id).ToList();
        var trf = list.Where(s => s.Type is PostingSourceType.TransferDispatch or PostingSourceType.TransferReceipt).Select(s => s.Id).Distinct().ToList();
        if (grn.Count > 0)
            foreach (var x in await db.GoodsReceipts.AsNoTracking().Where(g => grn.Contains(g.GoodsReceiptId)).Select(g => new { g.GoodsReceiptId, g.GrnNumber }).ToListAsync(ct))
                result[(PostingSourceType.GoodsReceipt, x.GoodsReceiptId)] = x.GrnNumber;
        if (dsp.Count > 0)
            foreach (var x in await db.SalesDispatches.AsNoTracking().Where(d => dsp.Contains(d.SalesDispatchId)).Select(d => new { d.SalesDispatchId, d.DispatchNumber }).ToListAsync(ct))
                result[(PostingSourceType.SalesDispatch, x.SalesDispatchId)] = x.DispatchNumber;
        if (adj.Count > 0)
            foreach (var x in await db.StockAdjustments.AsNoTracking().Where(a => adj.Contains(a.StockAdjustmentId)).Select(a => new { a.StockAdjustmentId, a.AdjustmentNumber }).ToListAsync(ct))
                result[(PostingSourceType.StockAdjustment, x.StockAdjustmentId)] = x.AdjustmentNumber;
        if (trf.Count > 0)
            foreach (var x in await db.StockTransfers.AsNoTracking().Where(t => trf.Contains(t.StockTransferId)).Select(t => new { t.StockTransferId, t.TransferNumber }).ToListAsync(ct))
            {
                result[(PostingSourceType.TransferDispatch, x.StockTransferId)] = x.TransferNumber;
                result[(PostingSourceType.TransferReceipt, x.StockTransferId)] = x.TransferNumber;
            }
        return result;
    }

    /// <summary>Detail page route of a ledger row's source document.</summary>
    public static string? Route(PostingSourceType type, int id) => type switch
    {
        PostingSourceType.GoodsReceipt => $"/goods-receipts/{id}",
        PostingSourceType.SalesDispatch => $"/dispatches/{id}",
        PostingSourceType.StockAdjustment => $"/adjustments/{id}",
        PostingSourceType.TransferDispatch or PostingSourceType.TransferReceipt => $"/transfers/{id}",
        _ => null,
    };
}
