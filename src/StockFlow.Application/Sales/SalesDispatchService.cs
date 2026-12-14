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
using StockFlow.Application.Sales.Contracts;
using StockFlow.Application.Security;
using StockFlow.Application.Settings;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Sales;
using StockFlow.Domain.Workflows;

namespace StockFlow.Application.Sales;

/// <summary>
/// Sales dispatches (M7-04; BR-SAL-05, 06, 09, 10; AT-02). Posting consumes the order line's reservation through the
/// posting engine (ConsumesReservation) and records the average cost as unit cost; reversal restores stock and the
/// reservation (RestoreReservations). Both run inside <see cref="IPostingUnitOfWork"/>.
/// </summary>
public sealed class SalesDispatchService(
    IStockFlowDbContext db,
    ICurrentUser user,
    IAuthorizationGuard guard,
    IAuditWriter audit,
    IDocumentNumberService numbers,
    IBusinessClock clock,
    ISettingsService settings,
    IPostingService posting,
    IPostingUnitOfWork unitOfWork,
    IPdfDocumentRenderer pdf) : ISalesDispatchService
{
    public const string EntityType = "SalesDispatch";

    public async Task<PagedResult<SalesDispatchListItemDto>> ListAsync(SalesDispatchFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SalesOrdersView);
        var query = db.SalesDispatches.AsNoTracking().InScope(user, d => d.WarehouseId);
        if (filter.Status is { } status) query = query.Where(d => d.Status == status);
        if (filter.SalesOrderId is { } soId) query = query.Where(d => d.SalesOrderId == soId);
        if (filter.CustomerId is { } customerId) query = query.Where(d => d.SalesOrder!.CustomerId == customerId);
        if (filter.WarehouseId is { } warehouseId) query = query.Where(d => d.WarehouseId == warehouseId);
        var (from, to) = OrderSupport.UtcRange(clock, filter.From, filter.To);
        if (from is { } f) query = query.Where(d => (d.PostedAt ?? d.CreatedAt) >= f);
        if (to is { } t) query = query.Where(d => (d.PostedAt ?? d.CreatedAt) < t);
        if (page.SearchTerm is { } s)
            query = query.Where(d => d.DispatchNumber.Contains(s) || d.SalesOrder!.SoNumber.Contains(s)
                                     || (d.CarrierReference != null && d.CarrierReference.Contains(s)));

        return await query.Select(d => new SalesDispatchListItemDto
        {
            SalesDispatchId = d.SalesDispatchId,
            DispatchNumber = d.DispatchNumber,
            Status = d.Status,
            Date = d.PostedAt ?? d.CreatedAt,
            SalesOrderId = d.SalesOrderId,
            SoNumber = d.SalesOrder!.SoNumber,
            CustomerId = d.SalesOrder.CustomerId,
            CustomerName = d.SalesOrder.Customer!.Name,
            WarehouseId = d.WarehouseId,
            WarehouseName = d.Warehouse!.Name,
            CarrierReference = d.CarrierReference,
            LineCount = d.Items.Count,
            TotalQuantity = d.Items.Sum(i => i.QuantityDispatched),
            DispatchedByName = db.Users.Where(u => u.Id == (d.PostedBy ?? d.CreatedBy)).Select(u => u.FullName).FirstOrDefault() ?? "",
        }).ToPagedResultAsync(page, "-Date", cancellationToken);
    }

    public async Task<SalesDispatchDto> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SalesOrdersView);
        return await BuildDtoAsync(id, cancellationToken);
    }

    public async Task<SalesDispatchDto> GetNewAsync(int salesOrderId, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SalesDispatchesPost);
        var so = await LoadSoAsync(salesOrderId, tracked: false, cancellationToken);
        so.EnsureCanDispatch();
        var template = new SalesDispatch { SalesOrderId = so.SalesOrderId, WarehouseId = so.WarehouseId, CreatedAt = clock.UtcNow, CreatedBy = user.RequireUserId() };
        return await ToDtoAsync(template, so, null, cancellationToken);
    }

    public async Task<SalesDispatchDto> CreateAsync(SalesDispatchSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SalesDispatchesPost);
        if (request.SalesOrderId <= 0) throw AppException.Validation("salesOrderId", "Choose the sales order to dispatch.");
        var id = await db.ExecuteInTransactionAsync(async ct =>
        {
            var so = await LoadSoAsync(request.SalesOrderId, tracked: false, ct);
            so.EnsureCanDispatch();
            var lines = await ValidateAsync(request, so, ct);
            var dispatch = new SalesDispatch
            {
                DispatchNumber = await numbers.NextAsync(DocumentType.DSP, ct),
                SalesOrderId = so.SalesOrderId,
                WarehouseId = so.WarehouseId,
                CarrierReference = OrderSupport.Clean(request.CarrierReference),
                Notes = OrderSupport.Clean(request.Notes),
            };
            foreach (var (soItem, quantity) in lines)
                dispatch.Items.Add(new SalesDispatchItem { SalesOrderItemId = soItem.SalesOrderItemId, ProductId = soItem.ProductId, QuantityDispatched = quantity });
            db.SalesDispatches.Add(dispatch);
            await db.SaveChangesAsync(ct);
            audit.Write(AuditActions.Create, EntityType, dispatch.SalesDispatchId.ToString(), $"{dispatch.DispatchNumber} created for {so.SoNumber}",
                new { dispatch.SalesOrderId, dispatch.CarrierReference, Lines = lines.Select(l => new { l.Item.SalesOrderItemId, l.Quantity }) });
            await db.SaveChangesAsync(ct);
            return dispatch.SalesDispatchId;
        }, cancellationToken);
        return await BuildDtoAsync(id, cancellationToken);
    }

    public async Task<SalesDispatchDto> UpdateAsync(int id, SalesDispatchSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SalesDispatchesPost);
        await db.ExecuteInTransactionAsync(async ct =>
        {
            var dispatch = await LoadAsync(id, ct);
            if (dispatch.Status != PostedDocumentStatus.Draft) throw AppException.AlreadyPosted(dispatch.DispatchNumber);
            OrderSupport.CheckVersion(db, dispatch, request.RowVersion);
            if (request.SalesOrderId != 0 && request.SalesOrderId != dispatch.SalesOrderId)
                throw AppException.Validation("salesOrderId", "The sales order of a dispatch can't change.");
            var so = await LoadSoAsync(dispatch.SalesOrderId, tracked: false, ct);
            so.EnsureCanDispatch();
            var lines = await ValidateAsync(request, so, ct);

            dispatch.CarrierReference = OrderSupport.Clean(request.CarrierReference);
            dispatch.Notes = OrderSupport.Clean(request.Notes);
            var wanted = lines.ToDictionary(l => l.Item.SalesOrderItemId);
            var removed = dispatch.Items.Where(i => !wanted.ContainsKey(i.SalesOrderItemId)).ToList();
            foreach (var item in removed) dispatch.Items.Remove(item);
            db.SalesDispatchItems.RemoveRange(removed);
            foreach (var (soItem, quantity) in lines)
            {
                var item = dispatch.Items.FirstOrDefault(i => i.SalesOrderItemId == soItem.SalesOrderItemId);
                if (item is null) dispatch.Items.Add(new SalesDispatchItem { SalesOrderItemId = soItem.SalesOrderItemId, ProductId = soItem.ProductId, QuantityDispatched = quantity });
                else item.QuantityDispatched = quantity;
            }
            db.Entry(dispatch).State = EntityState.Modified;
            audit.Write(AuditActions.Update, EntityType, id.ToString(), $"{dispatch.DispatchNumber} updated",
                new { dispatch.CarrierReference, Lines = lines.Select(l => new { l.Item.SalesOrderItemId, l.Quantity }) });
            await db.SaveChangesAsync(ct);
            return true;
        }, cancellationToken);
        return await BuildDtoAsync(id, cancellationToken);
    }

    public async Task DeleteAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SalesDispatchesPost);
        var dispatch = await LoadAsync(id, cancellationToken);
        if (dispatch.Status != PostedDocumentStatus.Draft) throw AppException.AlreadyPosted(dispatch.DispatchNumber);
        OrderSupport.CheckVersion(db, dispatch, rowVersion);
        db.SalesDispatchItems.RemoveRange(dispatch.Items);
        db.SalesDispatches.Remove(dispatch);
        audit.Write(AuditActions.Delete, EntityType, id.ToString(), $"{dispatch.DispatchNumber} deleted");
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<SalesDispatchDto> PostAsync(int id, byte[] rowVersion, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SalesDispatchesPost);
        await RequireInScopeAsync(id, cancellationToken);
        return await unitOfWork.RunAsync(idempotencyKey, $"POST /api/v1/sales-dispatches/{id}/post", IdempotencyService.ComputeHash(new { id, rowVersion }), async ct =>
        {
            var dispatch = await LoadAsync(id, ct);
            if (dispatch.Status != PostedDocumentStatus.Draft) throw AppException.AlreadyPosted(dispatch.DispatchNumber);
            OrderSupport.CheckVersion(db, dispatch, rowVersion);
            var so = await LoadSoAsync(dispatch.SalesOrderId, tracked: true, ct);
            so.EnsureCanDispatch();
            // BR-SAL-05 again against the order as it is now.
            CheckReserved(dispatch.Items.Select(i => (so.Items.First(x => x.SalesOrderItemId == i.SalesOrderItemId), i.QuantityDispatched)).ToList());

            var before = so.Status;
            dispatch.MarkPosted(user.RequireUserId(), clock.UtcNow);
            foreach (var item in dispatch.Items)
            {
                var soItem = so.Items.First(x => x.SalesOrderItemId == item.SalesOrderItemId);
                soItem.QuantityReserved -= item.QuantityDispatched;
                soItem.QuantityDispatched += item.QuantityDispatched;
            }
            so.RecalculateDispatchStatus(); // BR-SAL-06

            var result = await posting.PostAsync(new PostingRequest
            {
                SourceType = PostingSourceType.SalesDispatch,
                SourceId = dispatch.SalesDispatchId,
                IdempotencyKey = idempotencyKey,
                DocumentNumber = dispatch.DispatchNumber,
                Lines = dispatch.Items.Select(i => new PostingLine
                {
                    SourceLineId = i.SalesDispatchItemId,
                    ProductId = i.ProductId,
                    WarehouseId = dispatch.WarehouseId,
                    TransactionType = TransactionType.SalesDispatch,
                    Quantity = -i.QuantityDispatched,
                    UnitCost = null, // current average (BR-COST-02)
                    ConsumesReservation = true, // AT-02 / BR-SAL-05
                }).ToList(),
            }, ct);

            foreach (var item in dispatch.Items) item.UnitCost = result.LineFor(item.SalesDispatchItemId).UnitCost; // BR-SAL-10 (COGS)
            audit.Write(AuditActions.Post, EntityType, id.ToString(), $"{dispatch.DispatchNumber} posted; {so.SoNumber} is {EnumDisplay.Label(so.Status)}",
                new { SalesOrderStatus = new FieldChange(before, so.Status), Lines = dispatch.Items.Select(i => new { i.ProductId, i.QuantityDispatched, i.UnitCost }) });
            await db.SaveChangesAsync(ct);
            return await BuildDtoAsync(id, ct);
        }, cancellationToken);
    }

    public async Task<SalesDispatchDto> ReverseAsync(int id, string reason, byte[] rowVersion, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.ReversalsPost);
        await RequireInScopeAsync(id, cancellationToken);
        return await unitOfWork.RunAsync(idempotencyKey, $"POST /api/v1/sales-dispatches/{id}/reverse",
            IdempotencyService.ComputeHash(new { id, rowVersion, reason }), async ct =>
        {
            var dispatch = await LoadAsync(id, ct);
            PostedDocumentWorkflow.SalesDispatch.EnsureAllowed(dispatch.Status, DocumentActions.Reverse);
            OrderSupport.CheckVersion(db, dispatch, rowVersion);
            var so = await LoadSoAsync(dispatch.SalesOrderId, tracked: true, ct);
            so.EnsureCanReverseDispatch(); // BR-SAL-09: not while the SO is Closed

            var before = so.Status;
            dispatch.MarkReversed(user.RequireUserId(), clock.UtcNow, reason);
            foreach (var item in dispatch.Items)
            {
                var soItem = so.Items.First(x => x.SalesOrderItemId == item.SalesOrderItemId);
                soItem.QuantityDispatched -= item.QuantityDispatched;
                soItem.QuantityReserved += item.QuantityDispatched; // back into the line's reservation
            }
            so.RecalculateDispatchStatus();
            audit.Write(AuditActions.Reverse, EntityType, id.ToString(), $"{dispatch.DispatchNumber} reversed: {dispatch.ReverseReason}; {so.SoNumber} is {EnumDisplay.Label(so.Status)}",
                new { Reason = dispatch.ReverseReason, SalesOrderStatus = new FieldChange(before, so.Status) });

            await posting.ReverseAsync(new ReversalRequest
            {
                SourceType = PostingSourceType.SalesDispatch, SourceId = dispatch.SalesDispatchId, IdempotencyKey = idempotencyKey,
                DocumentNumber = dispatch.DispatchNumber, RestoreReservations = true,
            }, ct);
            await db.SaveChangesAsync(ct);
            return await BuildDtoAsync(id, ct);
        }, cancellationToken);
    }

    public async Task<byte[]> GetPdfAsync(int id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SalesOrdersView);
        var dto = await BuildDtoAsync(id, cancellationToken);
        var s = await settings.GetAsync(cancellationToken);
        var a = dto.ShippingAddress;
        var shipTo = new List<string> { dto.CustomerName };
        shipTo.AddRange(PdfFormat.Address(a.AddressLine1, a.AddressLine2, a.City, a.Region, a.PostalCode, a.Country));
        var warehouse = await db.Warehouses.AsNoTracking().FirstAsync(w => w.WarehouseId == dto.WarehouseId, cancellationToken);
        var from = new List<string> { $"{warehouse.Name} ({warehouse.Code})" };
        from.AddRange(PdfFormat.Address(warehouse.AddressLine1, warehouse.AddressLine2, warehouse.City, warehouse.Region, warehouse.PostalCode, warehouse.Country));
        // Delivery note: quantities only, never prices or costs.
        return pdf.Render(new PdfDocumentModel
        {
            CompanyName = s.CompanyName,
            Title = "Delivery note",
            Number = dto.DispatchNumber,
            Status = dto.Status == PostedDocumentStatus.Reversed ? "Reversed" : EnumDisplay.Label(dto.Status),
            Facts =
            [
                new("Sales order", dto.SoNumber),
                new("Carrier reference", dto.CarrierReference ?? "-"),
                new("Dispatched", PdfFormat.DateTime(dto.PostedAt is { } p ? clock.ToBusinessTime(p) : null)),
                new("Dispatched by", dto.PostedByName ?? dto.CreatedByName),
            ],
            Parties = [new PdfParty("Ship to", shipTo), new PdfParty("Ship from", from)],
            Table = new PdfTable(
                [new("SKU", 1.4f), new("Product", 4f), new("Quantity", 1.2f, PdfAlign.Right), new("Unit", 0.8f)],
                dto.Lines.Where(l => l.QuantityDispatched > 0).Select(l => (IReadOnlyList<string>)
                    [l.Sku, l.ProductName, PdfFormat.Qty(l.QuantityDispatched), l.UnitCode]).ToList()),
            Totals = [new("Total quantity", PdfFormat.Qty(dto.TotalQuantity))],
            Notes = dto.Notes,
            SignatureBoxes = ["Received in good condition (name and signature)", "Date"],
            Footer = $"Generated {PdfFormat.DateTime(clock.ToBusinessTime(clock.UtcNow))} by {user.FullName ?? user.UserName}",
        });
    }

    // ------------------------------------------------------------------ helpers

    private async Task RequireInScopeAsync(int id, CancellationToken ct)
    {
        var warehouseId = await db.SalesDispatches.AsNoTracking().Where(d => d.SalesDispatchId == id).Select(d => d.WarehouseId).FirstOrNotFoundAsync(ct);
        guard.RequireWarehouse(warehouseId);
    }

    private async Task<SalesDispatch> LoadAsync(int id, CancellationToken ct)
    {
        var dispatch = await db.SalesDispatches.Include(d => d.Items).Where(d => d.SalesDispatchId == id).FirstOrNotFoundAsync(ct);
        guard.RequireWarehouse(dispatch.WarehouseId);
        return dispatch;
    }

    private async Task<SalesOrder> LoadSoAsync(int id, bool tracked, CancellationToken ct)
    {
        var query = db.SalesOrders.Include(s => s.Items).Where(s => s.SalesOrderId == id);
        var so = await (tracked ? query : query.AsNoTracking()).FirstOrNotFoundAsync(ct);
        guard.RequireWarehouse(so.WarehouseId);
        return so;
    }

    private async Task<List<(SalesOrderItem Item, decimal Quantity)>> ValidateAsync(SalesDispatchSaveRequest r, SalesOrder so, CancellationToken ct)
    {
        var v = new OrderValidation();
        v.MaxLength("carrierReference", r.CarrierReference, "Carrier reference", 100);
        v.MaxLength("notes", r.Notes, "Notes", 1000);
        var requested = r.Lines.Where(l => l.Quantity != 0).ToList();
        if (requested.Count == 0) v.Add("lines", "Enter a quantity above 0 on at least one line.");
        var products = await OrderSupport.ProductsAsync(db, so.Items.Select(i => i.ProductId), ct);
        var result = new List<(SalesOrderItem, decimal)>();
        foreach (var group in requested.GroupBy(l => l.SalesOrderLineId))
        {
            var field = $"lines[{group.Key}].quantity";
            var item = so.Items.FirstOrDefault(i => i.SalesOrderItemId == group.Key);
            if (item is null) { v.Add(field, "This line is not on the sales order."); continue; }
            if (group.Count() > 1) { v.Add(field, "Enter each line once."); continue; }
            var quantity = group.Single().Quantity;
            v.Quantity(field, quantity, products[item.ProductId].AllowsDecimal);
            if (quantity > item.QuantityReserved) v.Add(field, $"At most {PdfFormat.Qty(item.QuantityReserved)} (reserved remaining).");
            result.Add((item, quantity));
        }
        v.ThrowIfAny();
        return result;
    }

    /// <summary>BR-SAL-05: dispatch quantity ≤ the line's remaining reservation → validation_failed under the line.</summary>
    private static void CheckReserved(IReadOnlyList<(SalesOrderItem Item, decimal Quantity)> lines)
    {
        var v = new OrderValidation();
        foreach (var (item, quantity) in lines)
            if (quantity > item.QuantityReserved)
                v.Add($"lines[{item.SalesOrderItemId}].quantity", $"At most {PdfFormat.Qty(item.QuantityReserved)} (reserved remaining).");
        v.ThrowIfAny();
    }

    private async Task<SalesDispatchDto> BuildDtoAsync(int id, CancellationToken ct)
    {
        var dispatch = await db.SalesDispatches.AsNoTracking().Include(d => d.Items).Where(d => d.SalesDispatchId == id).FirstOrNotFoundAsync(ct);
        guard.RequireWarehouse(dispatch.WarehouseId);
        var so = await db.SalesOrders.AsNoTracking().Include(s => s.Items).FirstAsync(s => s.SalesOrderId == dispatch.SalesOrderId, ct);
        var stockPostingId = dispatch.Status == PostedDocumentStatus.Draft ? (long?)null
            : await db.StockPostings.AsNoTracking()
                .Where(sp => sp.SourceType == PostingSourceType.SalesDispatch && sp.SourceId == id && !sp.IsReversal)
                .Select(sp => (long?)sp.StockPostingId).FirstOrDefaultAsync(ct);
        return await ToDtoAsync(dispatch, so, stockPostingId, ct);
    }

    private async Task<SalesDispatchDto> ToDtoAsync(SalesDispatch d, SalesOrder so, long? stockPostingId, CancellationToken ct)
    {
        var customerName = await db.Customers.AsNoTracking().Where(c => c.CustomerId == so.CustomerId).Select(c => c.Name).FirstAsync(ct);
        var warehouseName = await db.Warehouses.AsNoTracking().Where(w => w.WarehouseId == d.WarehouseId).Select(w => w.Name).FirstAsync(ct);
        var products = await OrderSupport.ProductsAsync(db, so.Items.Select(i => i.ProductId), ct);
        var names = await OrderSupport.NamesAsync(db, [d.CreatedBy, d.PostedBy, d.ReversedBy], ct);
        var canSeeCost = user.HasPermission(Permissions.ReversalsPost) || user.HasPermission(Permissions.SettingsManage);

        var mine = d.Items.ToDictionary(i => i.SalesOrderItemId);
        var lines = so.Items.OrderBy(i => i.LineNumber)
            .Where(i => mine.ContainsKey(i.SalesOrderItemId) || (d.Status == PostedDocumentStatus.Draft && i.QuantityReserved > 0))
            .Select(i =>
            {
                mine.TryGetValue(i.SalesOrderItemId, out var di);
                var product = products[i.ProductId];
                var posted = d.Status == PostedDocumentStatus.Posted && di is not null;
                return new SalesDispatchLineDto
                {
                    SalesDispatchLineId = di?.SalesDispatchItemId ?? 0,
                    SalesOrderLineId = i.SalesOrderItemId,
                    ProductId = i.ProductId,
                    Sku = product.Sku,
                    ProductName = product.Name,
                    UnitCode = product.UnitCode,
                    AllowsDecimal = product.AllowsDecimal,
                    QuantityOrdered = i.QuantityOrdered,
                    QuantityDispatchedBefore = posted ? i.QuantityDispatched - di!.QuantityDispatched : i.QuantityDispatched,
                    QuantityReservedRemaining = i.QuantityReserved,
                    QuantityDispatched = di?.QuantityDispatched ?? 0,
                    UnitCost = canSeeCost && d.Status != PostedDocumentStatus.Draft && di is not null ? di.UnitCost : null,
                };
            }).ToList();

        var actions = AllowedActions.For(PostedDocumentWorkflow.SalesDispatch, d.Status, user, user.CanAccessWarehouse(d.WarehouseId))
            .Add(DocumentActions.Edit, Permissions.SalesDispatchesPost, () => d.SalesDispatchId != 0)
            .Add(DocumentActions.Delete, Permissions.SalesDispatchesPost, () => d.SalesDispatchId != 0)
            .Add(DocumentActions.Post, Permissions.SalesDispatchesPost,
                () => d.SalesDispatchId != 0 && SalesOrderWorkflow.Instance.IsAllowed(so.Status, DocumentActions.CreateDispatch))
            .Add(DocumentActions.Reverse, Permissions.ReversalsPost, () => SalesOrderWorkflow.Instance.IsAllowed(so.Status, DocumentActions.Reverse))
            .AddExtra(OrderDocumentActions.Print, Permissions.SalesOrdersView, () => d.Status != PostedDocumentStatus.Draft)
            .Build();

        return new SalesDispatchDto
        {
            SalesDispatchId = d.SalesDispatchId,
            DispatchNumber = d.DispatchNumber,
            Status = d.Status,
            SalesOrderId = so.SalesOrderId,
            SoNumber = so.SoNumber,
            SalesOrderStatus = so.Status,
            CustomerId = so.CustomerId,
            CustomerName = customerName,
            WarehouseId = d.WarehouseId,
            WarehouseName = warehouseName,
            ShippingAddress = SalesOrderService.AddressOf(so),
            CarrierReference = d.CarrierReference,
            Notes = d.Notes,
            CreatedAt = d.CreatedAt,
            CreatedByName = names.Name(d.CreatedBy),
            PostedAt = d.PostedAt,
            PostedByName = names.Name(d.PostedBy),
            ReversedAt = d.ReversedAt,
            ReversedByName = names.Name(d.ReversedBy),
            ReverseReason = d.ReverseReason,
            StockPostingId = stockPostingId is { } sp ? (int)sp : null,
            Lines = lines,
            TotalQuantity = lines.Sum(l => l.QuantityDispatched),
            AllowedActions = actions,
            RowVersion = d.RowVersion,
        };
    }
}
