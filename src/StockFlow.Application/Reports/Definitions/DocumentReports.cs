using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Common;
using StockFlow.Domain.Enums;

namespace StockFlow.Application.Reports.Definitions;

/// <summary>R06 Adjustments (and acknowledged transfer variances, BR-TRF-07).</summary>
public sealed class AdjustmentsReport : ReportBase
{
    public const string TransferVarianceReason = "Transfer variance";

    public override string Code => "R06";
    public override string Name => "Adjustments";
    public override string Description => "Which stock adjustments and transfer variances changed stock, by whom and for how much?";
    public override ReportGroup Group => ReportGroup.MovementsAndDocuments;
    public override bool Dated => true;

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        new("number", "Number"), new("date", "Date", ReportColumnType.Date), new("warehouse", "Warehouse"), new("reason", "Reason"),
        new("status", "Status"), new("sku", "SKU"), new("change", "Change", ReportColumnType.Quantity), new("value", "Value", ReportColumnType.Money),
        new("createdBy", "Created by"), new("approvedBy", "Approved by"),
    ];

    public override IReadOnlyList<ReportFilterDefinition> Filters =>
        [EnumFilter<AdjustmentReason>("reason", "Reason"), EnumFilter<AdjustmentStatus>("status", "Status")];

    public override IReadOnlyList<string> TotalColumns => ["value"];

    public override async Task<IReadOnlyList<ReportRow>> RunAsync(ReportContext ctx, ReportFilter filter, int maxRows, CancellationToken ct)
    {
        var (start, end) = ctx.Range(filter);
        var reason = filter.GetEnum<AdjustmentReason>("reason");
        var status = filter.GetEnum<AdjustmentStatus>("status");

        var adjustments = ctx.InWarehouse(ctx.Db.StockAdjustments.AsNoTracking(), filter, a => a.WarehouseId);
        if (start is { } s) adjustments = adjustments.Where(a => (a.PostedAt ?? a.SubmittedAt ?? a.CreatedAt) >= s);
        if (end is { } e) adjustments = adjustments.Where(a => (a.PostedAt ?? a.SubmittedAt ?? a.CreatedAt) < e);
        if (reason is { } r) adjustments = adjustments.Where(a => a.Reason == r);
        if (status is { } st) adjustments = adjustments.Where(a => a.Status == st);
        var lines = await (from a in adjustments
                           from i in a.Items
                           orderby a.AdjustmentNumber, i.StockAdjustmentItemId
                           select new
                           {
                               a.AdjustmentNumber, Date = a.PostedAt ?? a.SubmittedAt ?? a.CreatedAt, Warehouse = a.Warehouse!.Name, a.Reason, a.Status,
                               i.Product!.Sku, Change = i.PostedQuantityChange ?? i.QuantityChange ?? (i.CountedQuantity - i.OnHandAtSubmit),
                               Cost = i.UnitCost ?? i.Product.AverageCost, a.CreatedBy, a.ApprovedBy,
                           }).Take(maxRows).ToListAsync(ct);

        var rows = lines.Select(l => (Number: l.AdjustmentNumber, l.Date, l.Warehouse, Reason: EnumDisplay.Label(l.Reason), Status: EnumDisplay.Label(l.Status),
            l.Sku, l.Change, l.Cost, CreatedBy: (Guid?)l.CreatedBy, l.ApprovedBy)).ToList();

        // Transfer variances (shortfall at the destination) appear here too, unless a reason/status filter excludes them.
        if (reason is null && status is null or AdjustmentStatus.Posted)
        {
            var transfers = ctx.InWarehouse(ctx.Db.StockTransfers.AsNoTracking(), filter, t => t.DestinationWarehouseId)
                .Where(t => t.Status == TransferStatus.VarianceReview || (t.Status == TransferStatus.Received && t.VarianceAcknowledgedAt != null));
            if (start is { } s2) transfers = transfers.Where(t => t.ReceivedAt >= s2);
            if (end is { } e2) transfers = transfers.Where(t => t.ReceivedAt < e2);
            var variances = await (from t in transfers
                                   from i in t.Items
                                   where i.QuantityDispatched - i.QuantityReceived != 0
                                   select new
                                   {
                                       t.TransferNumber, Date = t.ReceivedAt ?? t.CreatedAt, Warehouse = t.DestinationWarehouse!.Name, t.Status, i.VarianceReason,
                                       i.Product!.Sku, Change = i.QuantityReceived - i.QuantityDispatched, Cost = i.UnitCost ?? i.Product.AverageCost,
                                       t.ReceivedBy, t.VarianceAcknowledgedBy,
                                   }).Take(maxRows).ToListAsync(ct);
            rows.AddRange(variances.Select(v => (v.TransferNumber, v.Date, v.Warehouse,
                string.IsNullOrWhiteSpace(v.VarianceReason) ? TransferVarianceReason : $"{TransferVarianceReason}: {v.VarianceReason}",
                v.Status == TransferStatus.VarianceReview ? "Variance Review" : "Acknowledged", v.Sku, (decimal?)v.Change, v.Cost, v.ReceivedBy, v.VarianceAcknowledgedBy)));
        }

        var users = await ctx.UserNamesAsync(rows.SelectMany(r => new[] { r.CreatedBy, r.ApprovedBy }), ct);
        return rows.OrderBy(r => r.Date).ThenBy(r => r.Number, StringComparer.Ordinal).Take(maxRows)
            .Select(r => new ReportRow([
                r.Number, ctx.Clock.ToBusinessDate(r.Date), r.Warehouse, r.Reason, r.Status, r.Sku, r.Change,
                r.Change is { } c ? Math.Round(c * r.Cost, 2, MidpointRounding.AwayFromZero) : null,
                r.CreatedBy is { } cb ? users.GetValueOrDefault(cb) : null, r.ApprovedBy is { } ab ? users.GetValueOrDefault(ab) : null,
            ])).ToList();
    }
}

/// <summary>R07 Transfers and in transit.</summary>
public sealed class TransfersReport : ReportBase
{
    public override string Code => "R07";
    public override string Name => "Transfers and in transit";
    public override string Description => "What moved between warehouses, what is still on the way, and where were there variances?";
    public override ReportGroup Group => ReportGroup.MovementsAndDocuments;
    public override bool Dated => true;

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        new("number", "Number"), new("status", "Status"), new("created", "Created", ReportColumnType.Date), new("dispatched", "Dispatched", ReportColumnType.Date),
        new("received", "Received", ReportColumnType.Date), new("source", "Source"), new("destination", "Destination"), new("sku", "SKU"),
        new("requested", "Requested", ReportColumnType.Quantity), new("dispatchedQuantity", "Dispatched qty", ReportColumnType.Quantity),
        new("receivedQuantity", "Received qty", ReportColumnType.Quantity), new("variance", "Variance", ReportColumnType.Quantity),
        new("varianceReason", "Variance reason"),
    ];

    public override IReadOnlyList<ReportFilterDefinition> Filters =>
    [
        EnumFilter<TransferStatus>("status", "Status"),
        new("sourceWarehouseId", "Source", ReportFilterKind.Warehouse),
        new("destinationWarehouseId", "Destination", ReportFilterKind.Warehouse),
    ];

    public override async Task<IReadOnlyList<ReportRow>> RunAsync(ReportContext ctx, ReportFilter filter, int maxRows, CancellationToken ct)
    {
        var (start, end) = ctx.Range(filter);
        var q = ctx.Db.StockTransfers.AsNoTracking().InScopeAny(ctx.User, t => t.SourceWarehouseId, t => t.DestinationWarehouseId);
        if (filter.WarehouseId is { } w) q = q.Where(t => t.SourceWarehouseId == w || t.DestinationWarehouseId == w);
        if (filter.GetEnum<TransferStatus>("status") is { } st) q = q.Where(t => t.Status == st);
        if (filter.GetInt("sourceWarehouseId") is { } src) q = q.Where(t => t.SourceWarehouseId == src);
        if (filter.GetInt("destinationWarehouseId") is { } dst) q = q.Where(t => t.DestinationWarehouseId == dst);
        if (start is { } s) q = q.Where(t => t.CreatedAt >= s);
        if (end is { } e) q = q.Where(t => t.CreatedAt < e);
        var lines = await (from t in q
                           from i in t.Items
                           orderby t.TransferNumber, i.StockTransferItemId
                           select new
                           {
                               t.TransferNumber, t.Status, t.CreatedAt, t.DispatchedAt, t.ReceivedAt, Source = t.SourceWarehouse!.Name,
                               Destination = t.DestinationWarehouse!.Name, i.Product!.Sku, i.QuantityRequested, i.QuantityDispatched, i.QuantityReceived,
                               i.VarianceReason,
                           }).Take(maxRows).ToListAsync(ct);
        var clock = ctx.Clock;
        return lines.Select(l =>
        {
            var hasVariance = l.Status is TransferStatus.VarianceReview or TransferStatus.Received;
            return new ReportRow([
                l.TransferNumber, EnumDisplay.Label(l.Status), clock.ToBusinessDate(l.CreatedAt),
                l.DispatchedAt is { } d ? clock.ToBusinessDate(d) : null, l.ReceivedAt is { } r ? clock.ToBusinessDate(r) : null,
                l.Source, l.Destination, l.Sku, l.QuantityRequested, l.QuantityDispatched, l.QuantityReceived,
                hasVariance ? l.QuantityDispatched - l.QuantityReceived : null, l.VarianceReason,
            ]);
        }).ToList();
    }
}

/// <summary>R08 Purchase orders.</summary>
public sealed class PurchaseOrdersReport : ReportBase
{
    public override string Code => "R08";
    public override string Name => "Purchase orders";
    public override string Description => "Which purchase orders were placed, with whom, and how much has arrived?";
    public override ReportGroup Group => ReportGroup.MovementsAndDocuments;
    public override bool Dated => true;

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        new("number", "Number"), new("date", "Date", ReportColumnType.Date), new("supplier", "Supplier"), new("warehouse", "Warehouse"),
        new("status", "Status"), new("grandTotal", "Grand total", ReportColumnType.Money), new("orderedQuantity", "Ordered qty", ReportColumnType.Quantity),
        new("receivedQuantity", "Received qty", ReportColumnType.Quantity), new("percentReceived", "% received", ReportColumnType.Percent),
    ];

    public override IReadOnlyList<ReportFilterDefinition> Filters => [SupplierFilter, EnumFilter<PurchaseOrderStatus>("status", "Status")];

    public override IReadOnlyList<string> TotalColumns => ["grandTotal"];

    public override async Task<IReadOnlyList<ReportRow>> RunAsync(ReportContext ctx, ReportFilter filter, int maxRows, CancellationToken ct)
    {
        var q = ctx.InWarehouse(ctx.Db.PurchaseOrders.AsNoTracking(), filter, p => p.WarehouseId);
        if (filter.From is { } f) q = q.Where(p => p.OrderDate >= f);
        if (filter.To is { } t) q = q.Where(p => p.OrderDate <= t);
        if (filter.GetInt("supplierId") is { } s) q = q.Where(p => p.SupplierId == s);
        if (filter.GetEnum<PurchaseOrderStatus>("status") is { } st) q = q.Where(p => p.Status == st);
        var lines = await q.OrderBy(p => p.OrderDate).ThenBy(p => p.PoNumber).Take(maxRows)
            .Select(p => new
            {
                p.PoNumber, p.OrderDate, Supplier = p.Supplier!.Name, Warehouse = p.Warehouse!.Name, p.Status, p.GrandTotal,
                Ordered = p.Items.Sum(i => (decimal?)i.QuantityOrdered) ?? 0m, Received = p.Items.Sum(i => (decimal?)i.QuantityReceived) ?? 0m,
            }).ToListAsync(ct);
        return lines.Select(l => new ReportRow([
            l.PoNumber, l.OrderDate, l.Supplier, l.Warehouse, EnumDisplay.Label(l.Status), l.GrandTotal, l.Ordered, l.Received,
            l.Ordered == 0 ? 0m : Math.Round(l.Received / l.Ordered * 100m, 1, MidpointRounding.AwayFromZero),
        ])).ToList();
    }
}

/// <summary>R09 Goods receipts (posted).</summary>
public sealed class GoodsReceiptsReport : ReportBase
{
    public override string Code => "R09";
    public override string Name => "Goods receipts";
    public override string Description => "What was received from suppliers, at what cost?";
    public override ReportGroup Group => ReportGroup.MovementsAndDocuments;
    public override bool Dated => true;

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        new("grnNumber", "GRN number"), new("date", "Date", ReportColumnType.Date), new("poNumber", "PO number"), new("supplier", "Supplier"),
        new("warehouse", "Warehouse"), new("sku", "SKU"), new("quantity", "Quantity", ReportColumnType.Quantity),
        new("unitCost", "Unit cost", ReportColumnType.Price), new("value", "Value", ReportColumnType.Money),
    ];

    public override IReadOnlyList<ReportFilterDefinition> Filters => [SupplierFilter];

    public override IReadOnlyList<string> TotalColumns => ["value"];

    public override async Task<IReadOnlyList<ReportRow>> RunAsync(ReportContext ctx, ReportFilter filter, int maxRows, CancellationToken ct)
    {
        var (start, end) = ctx.Range(filter);
        var q = ctx.InWarehouse(ctx.Db.GoodsReceipts.AsNoTracking(), filter, g => g.WarehouseId).Where(g => g.Status == PostedDocumentStatus.Posted);
        if (start is { } s) q = q.Where(g => g.PostedAt >= s);
        if (end is { } e) q = q.Where(g => g.PostedAt < e);
        if (filter.GetInt("supplierId") is { } sup) q = q.Where(g => g.PurchaseOrder!.SupplierId == sup);
        var lines = await (from g in q
                           from i in g.Items
                           orderby g.PostedAt, g.GrnNumber, i.GoodsReceiptItemId
                           select new
                           {
                               g.GrnNumber, g.PostedAt, g.PurchaseOrder!.PoNumber, Supplier = g.PurchaseOrder.Supplier!.Name, Warehouse = g.Warehouse!.Name,
                               i.Product!.Sku, i.QuantityReceived, i.UnitCost,
                           }).Take(maxRows).ToListAsync(ct);
        return lines.Select(l => new ReportRow([
            l.GrnNumber, l.PostedAt is { } p ? ctx.Clock.ToBusinessDate(p) : null, l.PoNumber, l.Supplier, l.Warehouse, l.Sku, l.QuantityReceived, l.UnitCost,
            Math.Round(l.QuantityReceived * l.UnitCost, 2, MidpointRounding.AwayFromZero),
        ])).ToList();
    }
}

/// <summary>R10 Sales orders.</summary>
public sealed class SalesOrdersReport : ReportBase
{
    public override string Code => "R10";
    public override string Name => "Sales orders";
    public override string Description => "Which sales orders were taken, for whom, and how much has been dispatched?";
    public override ReportGroup Group => ReportGroup.MovementsAndDocuments;
    public override bool Dated => true;

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        new("number", "Number"), new("date", "Date", ReportColumnType.Date), new("customer", "Customer"), new("warehouse", "Warehouse"),
        new("status", "Status"), new("grandTotal", "Grand total", ReportColumnType.Money), new("orderedQuantity", "Ordered qty", ReportColumnType.Quantity),
        new("dispatchedQuantity", "Dispatched qty", ReportColumnType.Quantity),
    ];

    public override IReadOnlyList<ReportFilterDefinition> Filters => [CustomerFilter, EnumFilter<SalesOrderStatus>("status", "Status")];

    public override IReadOnlyList<string> TotalColumns => ["grandTotal"];

    public override async Task<IReadOnlyList<ReportRow>> RunAsync(ReportContext ctx, ReportFilter filter, int maxRows, CancellationToken ct)
    {
        var q = ctx.InWarehouse(ctx.Db.SalesOrders.AsNoTracking(), filter, s => s.WarehouseId);
        if (filter.From is { } f) q = q.Where(s => s.OrderDate >= f);
        if (filter.To is { } t) q = q.Where(s => s.OrderDate <= t);
        if (filter.GetInt("customerId") is { } c) q = q.Where(s => s.CustomerId == c);
        if (filter.GetEnum<SalesOrderStatus>("status") is { } st) q = q.Where(s => s.Status == st);
        var lines = await q.OrderBy(s => s.OrderDate).ThenBy(s => s.SoNumber).Take(maxRows)
            .Select(s => new
            {
                s.SoNumber, s.OrderDate, Customer = s.Customer!.Name, Warehouse = s.Warehouse!.Name, s.Status, s.GrandTotal,
                Ordered = s.Items.Sum(i => (decimal?)i.QuantityOrdered) ?? 0m, Dispatched = s.Items.Sum(i => (decimal?)i.QuantityDispatched) ?? 0m,
            }).ToListAsync(ct);
        return lines.Select(l => new ReportRow([l.SoNumber, l.OrderDate, l.Customer, l.Warehouse, EnumDisplay.Label(l.Status), l.GrandTotal, l.Ordered, l.Dispatched]))
            .ToList();
    }
}

/// <summary>R11 Dispatches and cost of goods (BR-SAL-10).</summary>
public sealed class DispatchesReport : ReportBase
{
    public override string Code => "R11";
    public override string Name => "Dispatches and cost of goods";
    public override string Description => "What was dispatched to customers, and what did it cost at moving average?";
    public override ReportGroup Group => ReportGroup.MovementsAndDocuments;
    public override bool Dated => true;

    public override IReadOnlyList<ReportColumn> Columns =>
    [
        new("dispatchNumber", "Dispatch number"), new("date", "Date", ReportColumnType.Date), new("soNumber", "SO number"), new("customer", "Customer"),
        new("warehouse", "Warehouse"), new("sku", "SKU"), new("quantity", "Quantity", ReportColumnType.Quantity),
        new("unitCost", "Unit cost", ReportColumnType.Price), new("costValue", "Cost value", ReportColumnType.Money),
    ];

    public override IReadOnlyList<ReportFilterDefinition> Filters => [CustomerFilter];

    public override IReadOnlyList<string> TotalColumns => ["costValue"];

    public override async Task<IReadOnlyList<ReportRow>> RunAsync(ReportContext ctx, ReportFilter filter, int maxRows, CancellationToken ct)
    {
        var (start, end) = ctx.Range(filter);
        var q = ctx.InWarehouse(ctx.Db.SalesDispatches.AsNoTracking(), filter, d => d.WarehouseId).Where(d => d.Status == PostedDocumentStatus.Posted);
        if (start is { } s) q = q.Where(d => d.PostedAt >= s);
        if (end is { } e) q = q.Where(d => d.PostedAt < e);
        if (filter.GetInt("customerId") is { } c) q = q.Where(d => d.SalesOrder!.CustomerId == c);
        var lines = await (from d in q
                           from i in d.Items
                           orderby d.PostedAt, d.DispatchNumber, i.SalesDispatchItemId
                           select new
                           {
                               d.DispatchNumber, d.PostedAt, d.SalesOrder!.SoNumber, Customer = d.SalesOrder.Customer!.Name, Warehouse = d.Warehouse!.Name,
                               i.Product!.Sku, i.QuantityDispatched, i.UnitCost,
                           }).Take(maxRows).ToListAsync(ct);
        return lines.Select(l => new ReportRow([
            l.DispatchNumber, l.PostedAt is { } p ? ctx.Clock.ToBusinessDate(p) : null, l.SoNumber, l.Customer, l.Warehouse, l.Sku, l.QuantityDispatched, l.UnitCost,
            Math.Round(l.QuantityDispatched * l.UnitCost, 2, MidpointRounding.AwayFromZero),
        ])).ToList();
    }
}
