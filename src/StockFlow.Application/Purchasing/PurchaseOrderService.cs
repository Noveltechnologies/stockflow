using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Documents;
using StockFlow.Application.Numbering;
using StockFlow.Application.Orders;
using StockFlow.Application.Purchasing.Contracts;
using StockFlow.Application.Security;
using StockFlow.Application.Settings;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Purchasing;
using StockFlow.Domain.Workflows;

namespace StockFlow.Application.Purchasing;

/// <summary>
/// Purchase orders (M6-02; BR-PUR-01..05, 09, 10; AT-10, AT-15, AT-16). See docs/architecture/orders-contracts.md for
/// the contract. Status changes go through the <see cref="PurchaseOrder"/> behaviour methods; every change is
/// audited in the same transaction; a warehouse out of scope reads as not_found.
/// </summary>
public sealed class PurchaseOrderService(
    IStockFlowDbContext db,
    ICurrentUser user,
    IAuthorizationGuard guard,
    IAuditWriter audit,
    IDocumentNumberService numbers,
    IBusinessClock clock,
    ISettingsService settings,
    IPdfDocumentRenderer pdf) : IPurchaseOrderService
{
    public const string EntityType = "PurchaseOrder";

    public async Task<PagedResult<PurchaseOrderListItemDto>> ListAsync(PurchaseOrderFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.PurchaseOrdersView);
        var query = db.PurchaseOrders.AsNoTracking().InScope(user, p => p.WarehouseId);
        if (PurchaseOrderTabs.StatusesFor(filter.Tab) is { } statuses) query = query.Where(p => statuses.Contains(p.Status));
        if (filter.Status is { } status) query = query.Where(p => p.Status == status);
        if (filter.SupplierId is { } supplierId) query = query.Where(p => p.SupplierId == supplierId);
        if (filter.WarehouseId is { } warehouseId) query = query.Where(p => p.WarehouseId == warehouseId);
        if (filter.From is { } from) query = query.Where(p => p.OrderDate >= from);
        if (filter.To is { } to) query = query.Where(p => p.OrderDate <= to);
        if (page.SearchTerm is { } s)
            query = query.Where(p => p.PoNumber.Contains(s) || (p.SupplierReference != null && p.SupplierReference.Contains(s)) || p.Supplier!.Name.Contains(s));

        var result = await query.Select(p => new PurchaseOrderListItemDto
        {
            PurchaseOrderId = p.PurchaseOrderId,
            PoNumber = p.PoNumber,
            Status = p.Status,
            OrderDate = p.OrderDate,
            ExpectedDate = p.ExpectedDate,
            SupplierId = p.SupplierId,
            SupplierName = p.Supplier!.Name,
            SupplierReference = p.SupplierReference,
            WarehouseId = p.WarehouseId,
            WarehouseName = p.Warehouse!.Name,
            LineCount = p.Items.Count,
            GrandTotal = p.GrandTotal,
            // Raw ratio here (translatable); rounded after paging.
            ReceivedPercent = p.Items.Sum(i => i.QuantityOrdered) == 0 ? 0
                : p.Items.Sum(i => i.QuantityReceived < i.QuantityOrdered ? i.QuantityReceived : i.QuantityOrdered) * 100m / p.Items.Sum(i => i.QuantityOrdered),
            CreatedByName = db.Users.Where(u => u.Id == p.CreatedBy).Select(u => u.FullName).FirstOrDefault() ?? "",
        }).ToPagedResultAsync(page, "-OrderDate,-PoNumber", cancellationToken);
        return result.Map(r => r with { ReceivedPercent = Math.Round(Math.Min(100m, r.ReceivedPercent), 0, MidpointRounding.AwayFromZero) });
    }

    public async Task<PurchaseOrderDto> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.PurchaseOrdersView);
        return await BuildDtoAsync(id, cancellationToken);
    }

    public async Task<PurchaseOrderDto> CreateAsync(PurchaseOrderSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.PurchaseOrdersCreate);
        var s = await settings.GetAsync(cancellationToken);
        await ValidateAsync(request, null, cancellationToken);
        var id = await db.ExecuteInTransactionAsync(async ct =>
        {
            var po = new PurchaseOrder { PoNumber = await numbers.NextAsync(DocumentType.PO, ct) };
            Apply(po, request, s.DefaultTaxRatePercent);
            db.PurchaseOrders.Add(po);
            await db.SaveChangesAsync(ct);
            audit.Write(AuditActions.Create, EntityType, po.PurchaseOrderId.ToString(), $"{po.PoNumber} created",
                new { po.SupplierId, po.WarehouseId, po.OrderDate, Lines = po.Items.Count, po.GrandTotal });
            await db.SaveChangesAsync(ct);
            return po.PurchaseOrderId;
        }, cancellationToken);
        return await BuildDtoAsync(id, cancellationToken);
    }

    public async Task<PurchaseOrderDto> UpdateAsync(int id, PurchaseOrderSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.PurchaseOrdersCreate);
        var s = await settings.GetAsync(cancellationToken);
        await db.ExecuteInTransactionAsync(async ct =>
        {
            var po = await LoadAsync(id, ct);
            OrderSupport.CheckVersion(db, po, request.RowVersion);
            po.EnsureEditable();
            await ValidateAsync(request, po, ct);

            // Two saves avoid transient unique-index clashes (PurchaseOrderId+LineNumber / +ProductId): first drop
            // every line whose product or position changes, then insert the new ones.
            var keep = KeptLines(po.Items.Select(i => (i.PurchaseOrderItemId, i.ProductId, i.LineNumber)),
                request.Lines.Select(l => (l.PurchaseOrderLineId, l.ProductId)).ToList());
            var removed = po.Items.Where(i => !keep.Contains(i.PurchaseOrderItemId)).ToList();
            if (removed.Count > 0)
            {
                foreach (var item in removed) po.Items.Remove(item);
                db.PurchaseOrderItems.RemoveRange(removed);
                await db.SaveChangesAsync(ct);
            }

            Apply(po, request, s.DefaultTaxRatePercent);
            db.Entry(po).State = EntityState.Modified; // always bump the row version
            audit.WriteUpdate(po, EntityType, po.PurchaseOrderId.ToString(), $"{po.PoNumber} updated ({po.Items.Count} lines, total {PdfFormat.Money(po.GrandTotal)})");
            await db.SaveChangesAsync(ct);
            return true;
        }, cancellationToken);
        return await BuildDtoAsync(id, cancellationToken);
    }

    public async Task DeleteAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.PurchaseOrdersCreate);
        var po = await LoadAsync(id, cancellationToken);
        OrderSupport.CheckVersion(db, po, rowVersion);
        PurchaseOrderWorkflow.Instance.EnsureAllowed(po.Status, DocumentActions.Delete);
        if (po.SubmittedAt is not null || po.CreatedBy != user.RequireUserId())
            throw new AppException(ErrorCodes.InvalidTransition, "Only a draft that was never submitted can be deleted, and only by its creator.",
                [new FieldError(ErrorCodes.InvalidTransition, "status", EnumDisplay.Label(po.Status))]);
        db.PurchaseOrderItems.RemoveRange(po.Items);
        db.PurchaseOrders.Remove(po);
        audit.Write(AuditActions.Delete, EntityType, id.ToString(), $"{po.PoNumber} deleted");
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<PurchaseOrderDto> SubmitAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.PurchaseOrdersCreate);
        var s = await settings.GetAsync(cancellationToken);
        return await ChangeAsync(id, rowVersion, async (po, ct) =>
        {
            PurchaseOrderWorkflow.Instance.EnsureAllowed(po.Status, DocumentActions.Submit);
            await EnsureReferencesActiveAsync(po, ct);
            po.Submit(user.RequireUserId(), clock.UtcNow, s.PoApprovalThreshold);
            audit.Write(AuditActions.Submit, EntityType, po.PurchaseOrderId.ToString(), $"{po.PoNumber} submitted (total {PdfFormat.Money(po.GrandTotal)})",
                new { po.GrandTotal, s.PoApprovalThreshold });
            if (po.IsAutoApproved)
                audit.Write(AuditActions.AutoApprove, EntityType, po.PurchaseOrderId.ToString(),
                    $"{po.PoNumber} approved automatically (total {PdfFormat.Money(po.GrandTotal)} ≤ threshold {PdfFormat.Money(s.PoApprovalThreshold)})",
                    new { po.GrandTotal, s.PoApprovalThreshold });
        }, cancellationToken);
    }

    public async Task<PurchaseOrderDto> ApproveAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.PurchaseOrdersApprove);
        return await ChangeAsync(id, rowVersion, (po, _) =>
        {
            po.Approve(user.RequireUserId(), clock.UtcNow);
            audit.Write(AuditActions.Approve, EntityType, po.PurchaseOrderId.ToString(), $"{po.PoNumber} approved");
            return Task.CompletedTask;
        }, cancellationToken);
    }

    public async Task<PurchaseOrderDto> RejectAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.PurchaseOrdersApprove);
        return await ChangeAsync(id, rowVersion, (po, _) =>
        {
            po.Reject(user.RequireUserId(), clock.UtcNow, reason);
            audit.Write(AuditActions.Reject, EntityType, po.PurchaseOrderId.ToString(), $"{po.PoNumber} rejected: {po.RejectedReason}", new { Reason = po.RejectedReason });
            return Task.CompletedTask;
        }, cancellationToken);
    }

    public async Task<PurchaseOrderDto> CancelAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.PurchaseOrdersCreate);
        return await ChangeAsync(id, rowVersion, (po, _) =>
        {
            po.Cancel(user.RequireUserId(), clock.UtcNow, reason);
            audit.Write(AuditActions.Cancel, EntityType, po.PurchaseOrderId.ToString(), $"{po.PoNumber} cancelled: {po.CancelReason}", new { Reason = po.CancelReason });
            return Task.CompletedTask;
        }, cancellationToken);
    }

    public async Task<PurchaseOrderDto> CloseAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.PurchaseOrdersApprove);
        return await ChangeAsync(id, rowVersion, (po, _) =>
        {
            po.Close(user.RequireUserId(), clock.UtcNow, reason);
            audit.Write(AuditActions.Close, EntityType, po.PurchaseOrderId.ToString(), $"{po.PoNumber} short-closed: {po.CloseReason}", new { Reason = po.CloseReason });
            return Task.CompletedTask;
        }, cancellationToken);
    }

    public async Task<byte[]> GetPdfAsync(int id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.PurchaseOrdersView);
        var dto = await BuildDtoAsync(id, cancellationToken);
        var s = await settings.GetAsync(cancellationToken);
        var supplier = await db.Suppliers.AsNoTracking().FirstAsync(x => x.SupplierId == dto.SupplierId, cancellationToken);
        var warehouse = await db.Warehouses.AsNoTracking().FirstAsync(x => x.WarehouseId == dto.WarehouseId, cancellationToken);
        var supplierLines = new List<string> { $"{supplier.Name} ({supplier.Code})" };
        supplierLines.AddRange(PdfFormat.Address(supplier.AddressLine1, supplier.AddressLine2, supplier.City, supplier.Region, supplier.PostalCode, supplier.Country));
        if (supplier.ContactPerson is not null) supplierLines.Add($"Attn: {supplier.ContactPerson}");
        if (supplier.TaxIdentifier is not null) supplierLines.Add($"Tax id: {supplier.TaxIdentifier}");
        var warehouseLines = new List<string> { $"{warehouse.Name} ({warehouse.Code})" };
        warehouseLines.AddRange(PdfFormat.Address(warehouse.AddressLine1, warehouse.AddressLine2, warehouse.City, warehouse.Region, warehouse.PostalCode, warehouse.Country));

        return pdf.Render(new PdfDocumentModel
        {
            CompanyName = s.CompanyName,
            Title = "Purchase order",
            Number = dto.PoNumber,
            Status = EnumDisplay.Label(dto.Status),
            Facts =
            [
                new("Order date", PdfFormat.Date(dto.OrderDate)),
                new("Expected", PdfFormat.Date(dto.ExpectedDate)),
                new("Supplier reference", dto.SupplierReference ?? "-"),
                new("Currency", dto.CurrencyCode),
                new("Ordered by", dto.CreatedByName),
                new("Approved by", dto.ApprovedByName is null ? "-" : dto.IsAutoApproved ? $"{dto.ApprovedByName} (automatic)" : dto.ApprovedByName),
            ],
            Parties = [new PdfParty("Supplier", supplierLines), new PdfParty("Deliver to", warehouseLines)],
            Table = new PdfTable(
            [
                new("#", 0.4f, PdfAlign.Right), new("SKU", 1.3f), new("Product", 2.7f), new("Qty", 1f, PdfAlign.Right), new("Unit", 0.9f),
                new("Unit price", 1.1f, PdfAlign.Right), new("Disc.", 0.7f, PdfAlign.Right), new("Tax", 0.7f, PdfAlign.Right), new("Line total", 1.2f, PdfAlign.Right),
            ],
            dto.Lines.Select(l => (IReadOnlyList<string>)
            [
                l.LineNumber.ToString(), l.Sku, l.ProductName, PdfFormat.Qty(l.QuantityOrdered), l.UnitCode, PdfFormat.Price(l.UnitPrice),
                PdfFormat.Percent(l.DiscountPercent), PdfFormat.Percent(l.TaxRatePercent), PdfFormat.Money(l.LineTotal),
            ]).ToList()),
            Totals =
            [
                new("Sub-total", PdfFormat.Money(dto.SubTotal)),
                new("Discount", PdfFormat.Money(-dto.DiscountTotal)),
                new("Tax", PdfFormat.Money(dto.TaxTotal)),
                new($"Grand total ({dto.CurrencyCode})", PdfFormat.Money(dto.GrandTotal)),
            ],
            Notes = dto.Notes,
            Footer = $"Generated {PdfFormat.DateTime(clock.ToBusinessTime(clock.UtcNow))} by {user.FullName ?? user.UserName}",
        });
    }

    // ------------------------------------------------------------------ helpers

    private async Task<PurchaseOrder> LoadAsync(int id, CancellationToken ct)
    {
        var po = await db.PurchaseOrders.Include(p => p.Items).Where(p => p.PurchaseOrderId == id).FirstOrNotFoundAsync(ct);
        guard.RequireWarehouse(po.WarehouseId);
        return po;
    }

    private async Task<PurchaseOrderDto> ChangeAsync(int id, byte[] rowVersion, Func<PurchaseOrder, CancellationToken, Task> change, CancellationToken cancellationToken)
    {
        var po = await LoadAsync(id, cancellationToken);
        OrderSupport.CheckVersion(db, po, rowVersion);
        await change(po, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return await BuildDtoAsync(id, cancellationToken);
    }

    /// <summary>Lines that keep their row: same id, same product and same position in the request.</summary>
    internal static HashSet<int> KeptLines(IEnumerable<(int Id, int ProductId, short LineNumber)> existing, IReadOnlyList<(int? Id, int ProductId)> requested)
    {
        var keep = new HashSet<int>();
        var byId = existing.ToDictionary(e => e.Id);
        for (var i = 0; i < requested.Count; i++)
            if (requested[i].Id is { } lineId && byId.TryGetValue(lineId, out var e) && e.ProductId == requested[i].ProductId && e.LineNumber == i + 1)
                keep.Add(lineId);
        return keep;
    }

    /// <summary>BR-PUR-01/02 and field formats; throws validation_failed or inactive_reference.</summary>
    private async Task ValidateAsync(PurchaseOrderSaveRequest r, PurchaseOrder? existing, CancellationToken ct)
    {
        var v = new OrderValidation();
        if (r.SupplierId is not { } supplierId) v.Add("supplierId", "Choose a supplier.");
        else
        {
            var supplier = await db.Suppliers.AsNoTracking().Where(x => x.SupplierId == supplierId).Select(x => new { x.Code, x.IsActive }).FirstOrDefaultAsync(ct);
            if (supplier is null) v.Add("supplierId", "Choose a supplier.");
            else if (!supplier.IsActive) v.Inactive("supplierId", $"Supplier {supplier.Code}");
        }
        if (r.WarehouseId is not { } warehouseId) v.Add("warehouseId", "Choose the receiving warehouse.");
        else
        {
            var warehouse = await db.Warehouses.AsNoTracking().Where(x => x.WarehouseId == warehouseId).Select(x => new { x.Code, x.IsActive }).FirstOrDefaultAsync(ct);
            if (warehouse is null || !user.CanAccessWarehouse(warehouseId)) v.Add("warehouseId", "Choose a warehouse in your scope.");
            else if (!warehouse.IsActive) v.Inactive("warehouseId", $"Warehouse {warehouse.Code}");
        }
        var orderDate = r.OrderDate ?? existing?.OrderDate ?? clock.Today;
        if (r.ExpectedDate is { } expected && expected < orderDate) v.Add("expectedDate", "The expected date can't be before the order date.");
        v.MaxLength("supplierReference", r.SupplierReference, "Supplier reference", 50);
        v.MaxLength("notes", r.Notes, "Notes", 1000);
        await OrderSupport.ValidateLinesAsync(db, Lines(r), v, ct);
        v.ThrowIfAny();
    }

    private static List<PricedLineInput> Lines(PurchaseOrderSaveRequest r) =>
        r.Lines.Select(l => new PricedLineInput(l.PurchaseOrderLineId, l.ProductId, l.Quantity, l.UnitPrice, l.DiscountPercent, l.TaxRatePercent)).ToList();

    /// <summary>Copies a validated request onto the draft and recalculates totals (BR-GEN-08).</summary>
    private void Apply(PurchaseOrder po, PurchaseOrderSaveRequest r, decimal defaultTax)
    {
        po.SupplierId = r.SupplierId!.Value;
        po.WarehouseId = r.WarehouseId!.Value;
        po.OrderDate = r.OrderDate ?? (po.OrderDate == default ? clock.Today : po.OrderDate);
        po.ExpectedDate = r.ExpectedDate;
        po.SupplierReference = OrderSupport.Clean(r.SupplierReference);
        po.Notes = OrderSupport.Clean(r.Notes);
        var existing = po.Items.ToDictionary(i => i.PurchaseOrderItemId);
        for (var i = 0; i < r.Lines.Count; i++)
        {
            var l = r.Lines[i];
            if (l.PurchaseOrderLineId is not { } lineId || !existing.TryGetValue(lineId, out var item))
            {
                item = new PurchaseOrderItem { LineNumber = (short)(i + 1), ProductId = l.ProductId };
                po.Items.Add(item);
            }
            item.QuantityOrdered = l.Quantity;
            item.UnitPrice = l.UnitPrice;
            item.DiscountPercent = l.DiscountPercent;
            item.TaxRatePercent = l.TaxRatePercent ?? defaultTax;
        }
        po.RecalculateTotals();
    }

    /// <summary>Submit re-checks supplier, warehouse and products (they may have been deactivated since the save).</summary>
    private async Task EnsureReferencesActiveAsync(PurchaseOrder po, CancellationToken ct)
    {
        var v = new OrderValidation();
        var supplier = await db.Suppliers.AsNoTracking().Where(x => x.SupplierId == po.SupplierId).Select(x => new { x.Code, x.IsActive }).FirstAsync(ct);
        if (!supplier.IsActive) v.Inactive("supplierId", $"Supplier {supplier.Code}");
        var warehouse = await db.Warehouses.AsNoTracking().Where(x => x.WarehouseId == po.WarehouseId).Select(x => new { x.Code, x.IsActive }).FirstAsync(ct);
        if (!warehouse.IsActive) v.Inactive("warehouseId", $"Warehouse {warehouse.Code}");
        var products = await OrderSupport.ProductsAsync(db, po.Items.Select(i => i.ProductId), ct);
        foreach (var item in po.Items.OrderBy(i => i.LineNumber))
            if (!products[item.ProductId].IsActive) v.Inactive($"lines[{item.LineNumber - 1}].productId", $"Product {products[item.ProductId].Sku}");
        v.ThrowIfAny();
    }

    private async Task<PurchaseOrderDto> BuildDtoAsync(int id, CancellationToken ct)
    {
        var p = await db.PurchaseOrders.AsNoTracking()
            .Include(x => x.Supplier).Include(x => x.Warehouse)
            .Include(x => x.Items).ThenInclude(i => i.Product!).ThenInclude(pr => pr.UnitOfMeasure)
            .AsSplitQuery()
            .Where(x => x.PurchaseOrderId == id).FirstOrNotFoundAsync(ct);
        guard.RequireWarehouse(p.WarehouseId);
        var s = await settings.GetAsync(ct);
        var tolerance = s.ReceiptTolerancePercent;

        var receipts = await db.GoodsReceipts.AsNoTracking().Where(r => r.PurchaseOrderId == id)
            .Select(r => new
            {
                r.GoodsReceiptId, r.GrnNumber, r.Status, r.PostedAt, r.CreatedAt, r.PostedBy, r.CreatedBy,
                Lines = r.Items.Select(i => new { i.Product!.Sku, i.QuantityReceived }).ToList(),
            }).ToListAsync(ct);

        var rejected = p.Status == PurchaseOrderStatus.Draft && p.RejectedReason is not null;
        var rejection = rejected
            ? await db.AuditLogs.AsNoTracking()
                .Where(a => a.EntityType == EntityType && a.EntityId == id.ToString() && a.Action == AuditActions.Reject)
                .OrderByDescending(a => a.AuditLogId).Select(a => new { a.OccurredAt, a.UserId, a.UserName }).FirstOrDefaultAsync(ct)
            : null;

        var names = await OrderSupport.NamesAsync(db,
            [p.CreatedBy, p.SubmittedBy, p.ApprovedBy, p.ClosedBy, p.CancelledBy, rejection?.UserId, .. receipts.Select(r => (Guid?)(r.PostedBy ?? r.CreatedBy))], ct);

        var me = user.UserId;
        var actions = AllowedActions.For(PurchaseOrderWorkflow.Instance, p.Status, user, user.CanAccessWarehouse(p.WarehouseId))
            .Add(DocumentActions.Edit, Permissions.PurchaseOrdersCreate)
            .Add(DocumentActions.Delete, Permissions.PurchaseOrdersCreate, () => p.SubmittedAt is null && p.CreatedBy == me)
            .Add(DocumentActions.Submit, Permissions.PurchaseOrdersCreate)
            .Add(DocumentActions.Approve, Permissions.PurchaseOrdersApprove, () => me != p.CreatedBy && me != p.SubmittedBy)
            .Add(DocumentActions.Reject, Permissions.PurchaseOrdersApprove, () => me != p.CreatedBy && me != p.SubmittedBy)
            .Add(DocumentActions.Cancel, Permissions.PurchaseOrdersCreate, () => p.Items.All(i => i.QuantityReceived == 0))
            .Add(DocumentActions.Close, Permissions.PurchaseOrdersApprove)
            .Add(DocumentActions.CreateReceipt, Permissions.GoodsReceiptsPost)
            .AddExtra(OrderDocumentActions.Print, Permissions.PurchaseOrdersView, () => p.Status != PurchaseOrderStatus.Draft)
            .Build();

        return new PurchaseOrderDto
        {
            PurchaseOrderId = p.PurchaseOrderId,
            PoNumber = p.PoNumber,
            Status = p.Status,
            SupplierId = p.SupplierId,
            SupplierCode = p.Supplier!.Code,
            SupplierName = p.Supplier.Name,
            WarehouseId = p.WarehouseId,
            WarehouseCode = p.Warehouse!.Code,
            WarehouseName = p.Warehouse.Name,
            OrderDate = p.OrderDate,
            ExpectedDate = p.ExpectedDate,
            SupplierReference = p.SupplierReference,
            Notes = p.Notes,
            SubTotal = p.SubTotal,
            DiscountTotal = p.DiscountTotal,
            TaxTotal = p.TaxTotal,
            GrandTotal = p.GrandTotal,
            CurrencyCode = s.CurrencyCode,
            ApprovalThreshold = s.PoApprovalThreshold,
            ReceiptTolerancePercent = tolerance,
            CreatedAt = p.CreatedAt,
            CreatedById = p.CreatedBy,
            CreatedByName = names.Name(p.CreatedBy),
            SubmittedAt = p.SubmittedAt,
            SubmittedById = p.SubmittedBy,
            SubmittedByName = names.Name(p.SubmittedBy),
            ApprovedAt = p.ApprovedAt,
            ApprovedById = p.ApprovedBy,
            ApprovedByName = names.Name(p.ApprovedBy),
            IsAutoApproved = p.IsAutoApproved,
            RejectedReason = rejected ? p.RejectedReason : null,
            RejectedAt = rejection?.OccurredAt,
            RejectedByName = rejection is null ? null : rejection.UserId is { } rid ? names.Name(rid) : rejection.UserName,
            CloseReason = p.CloseReason,
            ClosedAt = p.ClosedAt,
            ClosedByName = names.Name(p.ClosedBy),
            CancelReason = p.CancelReason,
            CancelledAt = p.CancelledAt,
            CancelledByName = names.Name(p.CancelledBy),
            Lines = p.Items.OrderBy(i => i.LineNumber).Select(i => new PurchaseOrderLineDto
            {
                PurchaseOrderLineId = i.PurchaseOrderItemId,
                LineNumber = i.LineNumber,
                ProductId = i.ProductId,
                Sku = i.Product!.Sku,
                ProductName = i.Product.Name,
                UnitCode = i.Product.UnitOfMeasure!.Code,
                AllowsDecimal = i.Product.UnitOfMeasure.AllowsDecimal,
                QuantityOrdered = i.QuantityOrdered,
                QuantityReceived = i.QuantityReceived,
                QuantityOutstanding = Math.Max(0, i.QuantityOrdered - i.QuantityReceived),
                MaxReceivableQuantity = OrderSupport.MaxReceivable(i.QuantityOrdered, i.QuantityReceived, tolerance),
                UnitPrice = i.UnitPrice,
                DiscountPercent = i.DiscountPercent,
                TaxRatePercent = i.TaxRatePercent,
                GrossAmount = i.GrossAmount,
                DiscountAmount = i.DiscountAmount,
                TaxAmount = i.TaxAmount,
                LineTotal = i.LineTotal,
            }).ToList(),
            Receipts = receipts.OrderByDescending(r => r.PostedAt ?? r.CreatedAt).Select(r => new GoodsReceiptSummaryDto
            {
                GoodsReceiptId = r.GoodsReceiptId,
                GrnNumber = r.GrnNumber,
                Status = r.Status,
                Date = r.PostedAt ?? r.CreatedAt,
                LineCount = r.Lines.Count,
                TotalQuantity = r.Lines.Sum(l => l.QuantityReceived),
                LinesSummary = OrderSupport.LinesSummary(r.Lines.Select(l => (l.Sku, l.QuantityReceived)).ToList()),
                ReceivedByName = names.Name(r.PostedBy ?? r.CreatedBy),
            }).ToList(),
            AllowedActions = actions,
            RowVersion = p.RowVersion,
        };
    }
}
