using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Documents;
using StockFlow.Application.Idempotency;
using StockFlow.Application.Inventory.Posting;
using StockFlow.Application.Numbering;
using StockFlow.Application.Orders;
using StockFlow.Application.Purchasing.Contracts;
using StockFlow.Application.Security;
using StockFlow.Application.Settings;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Calculations;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Purchasing;
using StockFlow.Domain.Workflows;

namespace StockFlow.Application.Purchasing;

/// <summary>
/// Goods receipts (M6-04/05; BR-PUR-06..08, 11, 12, BR-COST-03; AT-06, AT-11, AT-12). Posting and reversal run inside
/// <see cref="IPostingUnitOfWork"/> and write stock only through <see cref="IPostingService"/> (posting-engine.md).
/// </summary>
public sealed class GoodsReceiptService(
    IStockFlowDbContext db,
    ICurrentUser user,
    IAuthorizationGuard guard,
    IAuditWriter audit,
    IDocumentNumberService numbers,
    IBusinessClock clock,
    ISettingsService settings,
    IPostingService posting,
    IPostingUnitOfWork unitOfWork,
    IPdfDocumentRenderer pdf) : IGoodsReceiptService
{
    public const string EntityType = "GoodsReceipt";

    public async Task<PagedResult<GoodsReceiptListItemDto>> ListAsync(GoodsReceiptFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.PurchaseOrdersView);
        var query = db.GoodsReceipts.AsNoTracking().InScope(user, g => g.WarehouseId);
        if (filter.Status is { } status) query = query.Where(g => g.Status == status);
        if (filter.PurchaseOrderId is { } poId) query = query.Where(g => g.PurchaseOrderId == poId);
        if (filter.SupplierId is { } supplierId) query = query.Where(g => g.PurchaseOrder!.SupplierId == supplierId);
        if (filter.WarehouseId is { } warehouseId) query = query.Where(g => g.WarehouseId == warehouseId);
        var (from, to) = OrderSupport.UtcRange(clock, filter.From, filter.To);
        if (from is { } f) query = query.Where(g => (g.PostedAt ?? g.CreatedAt) >= f);
        if (to is { } t) query = query.Where(g => (g.PostedAt ?? g.CreatedAt) < t);
        if (page.SearchTerm is { } s)
            query = query.Where(g => g.GrnNumber.Contains(s) || g.PurchaseOrder!.PoNumber.Contains(s)
                                     || (g.SupplierDeliveryNote != null && g.SupplierDeliveryNote.Contains(s)));

        return await query.Select(g => new GoodsReceiptListItemDto
        {
            GoodsReceiptId = g.GoodsReceiptId,
            GrnNumber = g.GrnNumber,
            Status = g.Status,
            Date = g.PostedAt ?? g.CreatedAt,
            PurchaseOrderId = g.PurchaseOrderId,
            PoNumber = g.PurchaseOrder!.PoNumber,
            SupplierId = g.PurchaseOrder.SupplierId,
            SupplierName = g.PurchaseOrder.Supplier!.Name,
            WarehouseId = g.WarehouseId,
            WarehouseName = g.Warehouse!.Name,
            SupplierDeliveryNote = g.SupplierDeliveryNote,
            LineCount = g.Items.Count,
            TotalQuantity = g.Items.Sum(i => i.QuantityReceived),
            ReceivedByName = db.Users.Where(u => u.Id == (g.PostedBy ?? g.CreatedBy)).Select(u => u.FullName).FirstOrDefault() ?? "",
        }).ToPagedResultAsync(page, "-Date", cancellationToken);
    }

    public async Task<GoodsReceiptDto> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.PurchaseOrdersView);
        return await BuildDtoAsync(id, cancellationToken);
    }

    public async Task<GoodsReceiptDto> GetNewAsync(int purchaseOrderId, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.GoodsReceiptsPost);
        var po = await LoadPoAsync(purchaseOrderId, tracked: false, cancellationToken);
        po.EnsureCanReceive();
        var template = new GoodsReceipt { PurchaseOrderId = po.PurchaseOrderId, WarehouseId = po.WarehouseId, CreatedAt = clock.UtcNow, CreatedBy = user.RequireUserId() };
        return await ToDtoAsync(template, po, null, cancellationToken);
    }

    public async Task<GoodsReceiptDto> CreateAsync(GoodsReceiptSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.GoodsReceiptsPost);
        if (request.PurchaseOrderId <= 0) throw AppException.Validation("purchaseOrderId", "Choose the purchase order to receive against.");
        var s = await settings.GetAsync(cancellationToken);
        var id = await db.ExecuteInTransactionAsync(async ct =>
        {
            var po = await LoadPoAsync(request.PurchaseOrderId, tracked: false, ct);
            po.EnsureCanReceive();
            var lines = await ValidateAsync(request, po, s.ReceiptTolerancePercent, ct);
            var receipt = new GoodsReceipt
            {
                GrnNumber = await numbers.NextAsync(DocumentType.GRN, ct),
                PurchaseOrderId = po.PurchaseOrderId,
                WarehouseId = po.WarehouseId, // BR-PUR-06: into the PO's warehouse
                SupplierDeliveryNote = OrderSupport.Clean(request.SupplierDeliveryNote),
                Notes = OrderSupport.Clean(request.Notes),
            };
            foreach (var (poItem, quantity) in lines)
                receipt.Items.Add(new GoodsReceiptItem
                {
                    PurchaseOrderItemId = poItem.PurchaseOrderItemId, ProductId = poItem.ProductId, QuantityReceived = quantity, UnitCost = poItem.NetUnitPrice,
                });
            db.GoodsReceipts.Add(receipt);
            await db.SaveChangesAsync(ct);
            audit.Write(AuditActions.Create, EntityType, receipt.GoodsReceiptId.ToString(), $"{receipt.GrnNumber} created for {po.PoNumber}",
                new { receipt.PurchaseOrderId, receipt.SupplierDeliveryNote, Lines = lines.Select(l => new { l.Item.PurchaseOrderItemId, l.Quantity }) });
            await db.SaveChangesAsync(ct);
            return receipt.GoodsReceiptId;
        }, cancellationToken);
        return await BuildDtoAsync(id, cancellationToken);
    }

    public async Task<GoodsReceiptDto> UpdateAsync(int id, GoodsReceiptSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.GoodsReceiptsPost);
        var s = await settings.GetAsync(cancellationToken);
        await db.ExecuteInTransactionAsync(async ct =>
        {
            var receipt = await LoadAsync(id, ct);
            if (receipt.Status != PostedDocumentStatus.Draft) throw AppException.AlreadyPosted(receipt.GrnNumber);
            OrderSupport.CheckVersion(db, receipt, request.RowVersion);
            if (request.PurchaseOrderId != 0 && request.PurchaseOrderId != receipt.PurchaseOrderId)
                throw AppException.Validation("purchaseOrderId", "The purchase order of a receipt can't change.");
            var po = await LoadPoAsync(receipt.PurchaseOrderId, tracked: false, ct);
            po.EnsureCanReceive();
            var lines = await ValidateAsync(request, po, s.ReceiptTolerancePercent, ct);

            receipt.SupplierDeliveryNote = OrderSupport.Clean(request.SupplierDeliveryNote);
            receipt.Notes = OrderSupport.Clean(request.Notes);
            var wanted = lines.ToDictionary(l => l.Item.PurchaseOrderItemId);
            var removed = receipt.Items.Where(i => !wanted.ContainsKey(i.PurchaseOrderItemId)).ToList();
            foreach (var item in removed) receipt.Items.Remove(item);
            db.GoodsReceiptItems.RemoveRange(removed);
            foreach (var (poItem, quantity) in lines)
            {
                var item = receipt.Items.FirstOrDefault(i => i.PurchaseOrderItemId == poItem.PurchaseOrderItemId);
                if (item is null)
                    receipt.Items.Add(new GoodsReceiptItem { PurchaseOrderItemId = poItem.PurchaseOrderItemId, ProductId = poItem.ProductId, QuantityReceived = quantity, UnitCost = poItem.NetUnitPrice });
                else
                {
                    item.QuantityReceived = quantity;
                    item.UnitCost = poItem.NetUnitPrice;
                }
            }
            db.Entry(receipt).State = EntityState.Modified;
            audit.Write(AuditActions.Update, EntityType, id.ToString(), $"{receipt.GrnNumber} updated",
                new { receipt.SupplierDeliveryNote, Lines = lines.Select(l => new { l.Item.PurchaseOrderItemId, l.Quantity }) });
            await db.SaveChangesAsync(ct);
            return true;
        }, cancellationToken);
        return await BuildDtoAsync(id, cancellationToken);
    }

    public async Task DeleteAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.GoodsReceiptsPost);
        var receipt = await LoadAsync(id, cancellationToken);
        if (receipt.Status != PostedDocumentStatus.Draft) throw AppException.AlreadyPosted(receipt.GrnNumber);
        OrderSupport.CheckVersion(db, receipt, rowVersion);
        db.GoodsReceiptItems.RemoveRange(receipt.Items);
        db.GoodsReceipts.Remove(receipt);
        audit.Write(AuditActions.Delete, EntityType, id.ToString(), $"{receipt.GrnNumber} deleted");
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<GoodsReceiptDto> PostAsync(int id, byte[] rowVersion, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.GoodsReceiptsPost);
        await RequireInScopeAsync(id, cancellationToken);
        var s = await settings.GetAsync(cancellationToken);
        return await unitOfWork.RunAsync(idempotencyKey, $"POST /api/v1/goods-receipts/{id}/post", IdempotencyService.ComputeHash(new { id, rowVersion }), async ct =>
        {
            var receipt = await LoadAsync(id, ct);
            if (receipt.Status != PostedDocumentStatus.Draft) throw AppException.AlreadyPosted(receipt.GrnNumber); // AT-06
            OrderSupport.CheckVersion(db, receipt, rowVersion);
            var po = await LoadPoAsync(receipt.PurchaseOrderId, tracked: true, ct);
            po.EnsureCanReceive();

            // BR-PUR-07 again, against the PO as it is now (other receipts may have posted since the draft was saved).
            CheckTolerance(receipt.Items.Select(i => (po.Items.First(p => p.PurchaseOrderItemId == i.PurchaseOrderItemId), i.QuantityReceived)).ToList(),
                s.ReceiptTolerancePercent);

            var before = po.Status;
            receipt.MarkPosted(user.RequireUserId(), clock.UtcNow);
            foreach (var item in receipt.Items)
                po.Items.First(p => p.PurchaseOrderItemId == item.PurchaseOrderItemId).QuantityReceived += item.QuantityReceived;
            po.RecalculateReceiptStatus(); // BR-PUR-08
            audit.Write(AuditActions.Post, EntityType, id.ToString(), $"{receipt.GrnNumber} posted; {po.PoNumber} is {EnumDisplay.Label(po.Status)}",
                new { PurchaseOrderStatus = new FieldChange(before, po.Status), Lines = receipt.Items.Select(i => new { i.ProductId, i.QuantityReceived, i.UnitCost }) });

            await posting.PostAsync(new PostingRequest
            {
                SourceType = PostingSourceType.GoodsReceipt,
                SourceId = receipt.GoodsReceiptId,
                IdempotencyKey = idempotencyKey,
                DocumentNumber = receipt.GrnNumber,
                Lines = receipt.Items.Select(i => new PostingLine
                {
                    SourceLineId = i.GoodsReceiptItemId,
                    ProductId = i.ProductId,
                    WarehouseId = receipt.WarehouseId,
                    TransactionType = TransactionType.PurchaseReceipt,
                    Quantity = i.QuantityReceived,
                    UnitCost = i.UnitCost, // BR-COST-03: net PO price
                    UpdatesAverageCost = true,
                }).ToList(),
            }, ct);
            await db.SaveChangesAsync(ct);
            return await BuildDtoAsync(id, ct);
        }, cancellationToken);
    }

    public async Task<GoodsReceiptDto> ReverseAsync(int id, string reason, byte[] rowVersion, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.ReversalsPost);
        await RequireInScopeAsync(id, cancellationToken);
        return await unitOfWork.RunAsync(idempotencyKey, $"POST /api/v1/goods-receipts/{id}/reverse",
            IdempotencyService.ComputeHash(new { id, rowVersion, reason }), async ct =>
        {
            var receipt = await LoadAsync(id, ct);
            PostedDocumentWorkflow.GoodsReceipt.EnsureAllowed(receipt.Status, DocumentActions.Reverse);
            OrderSupport.CheckVersion(db, receipt, rowVersion);
            var po = await LoadPoAsync(receipt.PurchaseOrderId, tracked: true, ct);
            po.EnsureCanReverseReceipt(); // BR-PUR-11: not while the PO is Closed

            var before = po.Status;
            receipt.MarkReversed(user.RequireUserId(), clock.UtcNow, reason);
            foreach (var item in receipt.Items)
            {
                var poItem = po.Items.First(p => p.PurchaseOrderItemId == item.PurchaseOrderItemId);
                poItem.QuantityReceived = Math.Max(0, poItem.QuantityReceived - item.QuantityReceived);
            }
            po.RecalculateReceiptStatus();
            audit.Write(AuditActions.Reverse, EntityType, id.ToString(), $"{receipt.GrnNumber} reversed: {receipt.ReverseReason}; {po.PoNumber} is {EnumDisplay.Label(po.Status)}",
                new { Reason = receipt.ReverseReason, PurchaseOrderStatus = new FieldChange(before, po.Status) });

            // The engine refuses when the stock was already used (BR-INV-04 → insufficient_stock, AT-12).
            await posting.ReverseAsync(new ReversalRequest
            {
                SourceType = PostingSourceType.GoodsReceipt, SourceId = receipt.GoodsReceiptId, IdempotencyKey = idempotencyKey,
                DocumentNumber = receipt.GrnNumber, RestoreReservations = false,
            }, ct);
            await db.SaveChangesAsync(ct);
            return await BuildDtoAsync(id, ct);
        }, cancellationToken);
    }

    public async Task<byte[]> GetPdfAsync(int id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.PurchaseOrdersView);
        var dto = await BuildDtoAsync(id, cancellationToken);
        var s = await settings.GetAsync(cancellationToken);
        var warehouse = await db.Warehouses.AsNoTracking().FirstAsync(w => w.WarehouseId == dto.WarehouseId, cancellationToken);
        var warehouseLines = new List<string> { $"{warehouse.Name} ({warehouse.Code})" };
        warehouseLines.AddRange(PdfFormat.Address(warehouse.AddressLine1, warehouse.AddressLine2, warehouse.City, warehouse.Region, warehouse.PostalCode, warehouse.Country));
        return pdf.Render(new PdfDocumentModel
        {
            CompanyName = s.CompanyName,
            Title = "Goods receipt note",
            Number = dto.GrnNumber,
            Status = dto.Status == PostedDocumentStatus.Reversed ? $"Reversed {PdfFormat.DateTime(Local(dto.ReversedAt))}: {dto.ReverseReason}" : EnumDisplay.Label(dto.Status),
            Facts =
            [
                new("Purchase order", dto.PoNumber),
                new("Supplier delivery note", dto.SupplierDeliveryNote ?? "-"),
                new("Received by", dto.PostedByName ?? dto.CreatedByName),
                new("Received at", PdfFormat.DateTime(Local(dto.PostedAt))),
            ],
            Parties = [new PdfParty("Supplier", [dto.SupplierName]), new PdfParty("Received into", warehouseLines)],
            Table = new PdfTable(
                [new("SKU", 1.4f), new("Product", 3.3f), new("Ordered", 1f, PdfAlign.Right), new("Received", 1f, PdfAlign.Right), new("Unit", 0.9f)],
                dto.Lines.Where(l => l.QuantityReceived > 0).Select(l => (IReadOnlyList<string>)
                    [l.Sku, l.ProductName, PdfFormat.Qty(l.QuantityOrdered), PdfFormat.Qty(l.QuantityReceived), l.UnitCode]).ToList()),
            Totals = [new("Total quantity", PdfFormat.Qty(dto.TotalQuantity))],
            Notes = dto.Notes,
            SignatureBoxes = ["Received by (name and signature)", "Date"],
            Footer = $"Generated {PdfFormat.DateTime(clock.ToBusinessTime(clock.UtcNow))} by {user.FullName ?? user.UserName}",
        });
    }

    // ------------------------------------------------------------------ helpers

    private DateTime? Local(DateTime? utc) => utc is { } u ? clock.ToBusinessTime(u) : null;

    private async Task RequireInScopeAsync(int id, CancellationToken ct)
    {
        var warehouseId = await db.GoodsReceipts.AsNoTracking().Where(g => g.GoodsReceiptId == id).Select(g => g.WarehouseId).FirstOrNotFoundAsync(ct);
        guard.RequireWarehouse(warehouseId);
    }

    private async Task<GoodsReceipt> LoadAsync(int id, CancellationToken ct)
    {
        var receipt = await db.GoodsReceipts.Include(g => g.Items).Where(g => g.GoodsReceiptId == id).FirstOrNotFoundAsync(ct);
        guard.RequireWarehouse(receipt.WarehouseId);
        return receipt;
    }

    private async Task<PurchaseOrder> LoadPoAsync(int id, bool tracked, CancellationToken ct)
    {
        var query = db.PurchaseOrders.Include(p => p.Items).Where(p => p.PurchaseOrderId == id);
        var po = await (tracked ? query : query.AsNoTracking()).FirstOrNotFoundAsync(ct);
        guard.RequireWarehouse(po.WarehouseId);
        return po;
    }

    /// <summary>Lines with quantity above 0: on this PO (BR-PUR-06), quantity rules, within tolerance (BR-PUR-07). Field names lines[{poLineId}].x.</summary>
    private async Task<List<(PurchaseOrderItem Item, decimal Quantity)>> ValidateAsync(GoodsReceiptSaveRequest r, PurchaseOrder po, decimal tolerance, CancellationToken ct)
    {
        var v = new OrderValidation();
        v.MaxLength("supplierDeliveryNote", r.SupplierDeliveryNote, "Supplier delivery note", 50);
        v.MaxLength("notes", r.Notes, "Notes", 1000);
        var requested = r.Lines.Where(l => l.Quantity != 0).ToList();
        if (requested.Count == 0) v.Add("lines", "Enter a quantity above 0 on at least one line.");
        var products = await OrderSupport.ProductsAsync(db, po.Items.Select(i => i.ProductId), ct);
        var result = new List<(PurchaseOrderItem, decimal)>();
        foreach (var group in requested.GroupBy(l => l.PurchaseOrderLineId))
        {
            var field = $"lines[{group.Key}].quantity";
            var item = po.Items.FirstOrDefault(i => i.PurchaseOrderItemId == group.Key);
            if (item is null) { v.Add(field, "This line is not on the purchase order."); continue; }
            if (group.Count() > 1) { v.Add(field, "Enter each line once."); continue; }
            var quantity = group.Single().Quantity;
            v.Quantity(field, quantity, products[item.ProductId].AllowsDecimal);
            result.Add((item, quantity));
        }
        v.ThrowIfAny();
        CheckTolerance(result, tolerance);
        return result;
    }

    /// <summary>BR-PUR-07 (AT-11): cumulative received ≤ ordered × (1 + tolerance %) → 422 over_receipt per line over.</summary>
    private static void CheckTolerance(IReadOnlyList<(PurchaseOrderItem Item, decimal Quantity)> lines, decimal tolerance)
    {
        var over = lines.Where(l => l.Quantity > OrderSupport.MaxReceivable(l.Item.QuantityOrdered, l.Item.QuantityReceived, tolerance)).ToList();
        if (over.Count == 0) return;
        var first = over[0];
        if (over.Count == 1)
            throw AppException.OverReceipt(first.Quantity, first.Item.QuantityOrdered, tolerance, $"lines[{first.Item.PurchaseOrderItemId}].quantity");
        var errors = over.Select(l => new FieldError(ErrorCodes.OverReceipt, $"lines[{l.Item.PurchaseOrderItemId}].quantity",
            $"Ordered {PdfFormat.Qty(l.Item.QuantityOrdered)}, already received {PdfFormat.Qty(l.Item.QuantityReceived)}, tolerance {tolerance:0.##} %.")).ToList();
        throw new AppException(ErrorCodes.OverReceipt, $"{over.Count} lines would go over the ordered quantity (tolerance {tolerance:0.##} %).", errors,
            new OverReceiptDetails(first.Quantity, first.Item.QuantityOrdered, tolerance));
    }

    private async Task<GoodsReceiptDto> BuildDtoAsync(int id, CancellationToken ct)
    {
        var receipt = await db.GoodsReceipts.AsNoTracking().Include(g => g.Items).Where(g => g.GoodsReceiptId == id).FirstOrNotFoundAsync(ct);
        guard.RequireWarehouse(receipt.WarehouseId);
        var po = await db.PurchaseOrders.AsNoTracking().Include(p => p.Items).FirstAsync(p => p.PurchaseOrderId == receipt.PurchaseOrderId, ct);
        var stockPostingId = receipt.Status == PostedDocumentStatus.Draft ? (long?)null
            : await db.StockPostings.AsNoTracking()
                .Where(sp => sp.SourceType == PostingSourceType.GoodsReceipt && sp.SourceId == id && !sp.IsReversal)
                .Select(sp => (long?)sp.StockPostingId).FirstOrDefaultAsync(ct);
        return await ToDtoAsync(receipt, po, stockPostingId, ct);
    }

    private async Task<GoodsReceiptDto> ToDtoAsync(GoodsReceipt r, PurchaseOrder po, long? stockPostingId, CancellationToken ct)
    {
        var s = await settings.GetAsync(ct);
        var tolerance = s.ReceiptTolerancePercent;
        var supplierName = await db.Suppliers.AsNoTracking().Where(x => x.SupplierId == po.SupplierId).Select(x => x.Name).FirstAsync(ct);
        var warehouseName = await db.Warehouses.AsNoTracking().Where(x => x.WarehouseId == r.WarehouseId).Select(x => x.Name).FirstAsync(ct);
        var products = await OrderSupport.ProductsAsync(db, po.Items.Select(i => i.ProductId), ct);
        var names = await OrderSupport.NamesAsync(db, [r.CreatedBy, r.PostedBy, r.ReversedBy], ct);

        // Every PO line still open (drafts) plus the lines on this receipt.
        var mine = r.Items.ToDictionary(i => i.PurchaseOrderItemId);
        var lines = po.Items.OrderBy(i => i.LineNumber)
            .Where(i => mine.ContainsKey(i.PurchaseOrderItemId)
                        || (r.Status == PostedDocumentStatus.Draft && OrderSupport.MaxReceivable(i.QuantityOrdered, i.QuantityReceived, tolerance) > 0))
            .Select(i =>
            {
                mine.TryGetValue(i.PurchaseOrderItemId, out var gi);
                var product = products[i.ProductId];
                var before = r.Status == PostedDocumentStatus.Posted && gi is not null ? i.QuantityReceived - gi.QuantityReceived : i.QuantityReceived;
                var quantity = gi?.QuantityReceived ?? 0;
                var unitCost = gi?.UnitCost ?? i.NetUnitPrice;
                return new GoodsReceiptLineDto
                {
                    GoodsReceiptLineId = gi?.GoodsReceiptItemId ?? 0,
                    PurchaseOrderLineId = i.PurchaseOrderItemId,
                    ProductId = i.ProductId,
                    Sku = product.Sku,
                    ProductName = product.Name,
                    UnitCode = product.UnitCode,
                    AllowsDecimal = product.AllowsDecimal,
                    QuantityOrdered = i.QuantityOrdered,
                    QuantityReceivedBefore = before,
                    QuantityOutstanding = Math.Max(0, i.QuantityOrdered - before),
                    MaxReceivableQuantity = OrderSupport.MaxReceivable(i.QuantityOrdered, before, tolerance),
                    QuantityReceived = quantity,
                    UnitCost = unitCost,
                    LineValue = TotalsCalculator.RoundAmount(quantity * unitCost),
                };
            }).ToList();

        var actions = AllowedActions.For(PostedDocumentWorkflow.GoodsReceipt, r.Status, user, user.CanAccessWarehouse(r.WarehouseId))
            .Add(DocumentActions.Edit, Permissions.GoodsReceiptsPost, () => r.GoodsReceiptId != 0)
            .Add(DocumentActions.Delete, Permissions.GoodsReceiptsPost, () => r.GoodsReceiptId != 0)
            .Add(DocumentActions.Post, Permissions.GoodsReceiptsPost,
                () => r.GoodsReceiptId != 0 && PurchaseOrderWorkflow.Instance.IsAllowed(po.Status, DocumentActions.CreateReceipt))
            .Add(DocumentActions.Reverse, Permissions.ReversalsPost, () => PurchaseOrderWorkflow.Instance.IsAllowed(po.Status, DocumentActions.Reverse))
            .AddExtra(OrderDocumentActions.Print, Permissions.PurchaseOrdersView, () => r.Status != PostedDocumentStatus.Draft)
            .Build();

        return new GoodsReceiptDto
        {
            GoodsReceiptId = r.GoodsReceiptId,
            GrnNumber = r.GrnNumber,
            Status = r.Status,
            PurchaseOrderId = po.PurchaseOrderId,
            PoNumber = po.PoNumber,
            PurchaseOrderStatus = po.Status,
            SupplierId = po.SupplierId,
            SupplierName = supplierName,
            WarehouseId = r.WarehouseId,
            WarehouseName = warehouseName,
            SupplierDeliveryNote = r.SupplierDeliveryNote,
            Notes = r.Notes,
            ReceiptTolerancePercent = tolerance,
            CurrencyCode = s.CurrencyCode,
            CreatedAt = r.CreatedAt,
            CreatedByName = names.Name(r.CreatedBy),
            PostedAt = r.PostedAt,
            PostedByName = names.Name(r.PostedBy),
            ReversedAt = r.ReversedAt,
            ReversedByName = names.Name(r.ReversedBy),
            ReverseReason = r.ReverseReason,
            StockPostingId = stockPostingId is { } sp ? (int)sp : null,
            Lines = lines,
            TotalQuantity = lines.Sum(l => l.QuantityReceived),
            TotalValue = lines.Sum(l => l.LineValue),
            AllowedActions = actions,
            RowVersion = r.RowVersion,
        };
    }
}
