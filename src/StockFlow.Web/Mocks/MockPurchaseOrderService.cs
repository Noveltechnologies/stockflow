using StockFlow.Application.Common;
using StockFlow.Web.Services;
using StockFlow.Application.Lookups;
using StockFlow.Application.Purchasing.Contracts;
using StockFlow.Application.Security;
using StockFlow.Application.Settings;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Purchasing;
using StockFlow.Domain.Workflows;

namespace StockFlow.Web.Mocks;

/// <summary>In-memory <see cref="IPurchaseOrderService"/> (UI-R1). Registered only when no real implementation exists.</summary>
public sealed class MockPurchaseOrderService(OrdersMockStore store, ICurrentUser user, ISettingsService settings,
    IProductLookupService products, IPartnerLookupService partners)
    : MockServiceBase(store, user, settings, products, partners), IPurchaseOrderService
{
    public Task<PagedResult<PurchaseOrderListItemDto>> ListAsync(PurchaseOrderFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        Require(Permissions.PurchaseOrdersView);
        var statuses = PurchaseOrderTabs.StatusesFor(filter.Tab);
        lock (Store.Gate)
        {
            var rows = Store.PurchaseOrders
                .Where(p => User.CanAccessWarehouse(p.WarehouseId))
                .Where(p => statuses is null || statuses.Contains(p.Status))
                .Where(p => filter.Status is null || p.Status == filter.Status)
                .Where(p => filter.SupplierId is null || p.SupplierId == filter.SupplierId)
                .Where(p => filter.WarehouseId is null || p.WarehouseId == filter.WarehouseId)
                .Where(p => InRange(p.OrderDate, filter.From, filter.To))
                .Where(p => Matches(page.SearchTerm, p.PoNumber, p.SupplierReference, Store.SupplierInfo(p.SupplierId).Name))
                .Select(ToListItem)
                .ToList();
            return Task.FromResult(Page(rows, page, r => r.OrderByDescending(x => x.OrderDate).ThenByDescending(x => x.PoNumber)));
        }
    }

    public async Task<PurchaseOrderDto> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        Require(Permissions.PurchaseOrdersView);
        var s = await SettingsAsync(cancellationToken);
        lock (Store.Gate) return ToDto(Find(id), s);
    }

    public async Task<PurchaseOrderDto> CreateAsync(PurchaseOrderSaveRequest request, CancellationToken cancellationToken = default)
    {
        Require(Permissions.PurchaseOrdersCreate);
        var s = await SettingsAsync(cancellationToken);
        await ResolveAsync(request, cancellationToken);
        lock (Store.Gate)
        {
            var me = Me;
            var po = new PurchaseOrder
            {
                PurchaseOrderId = Store.NextId(),
                PoNumber = Store.NextNumber("PO"),
                CreatedAt = Store.UtcNow,
                CreatedBy = me,
            };
            Apply(po, request);
            Store.PurchaseOrders.Add(po);
            Store.Touch(po);
            return ToDto(po, s);
        }
    }

    public async Task<PurchaseOrderDto> UpdateAsync(int id, PurchaseOrderSaveRequest request, CancellationToken cancellationToken = default)
    {
        Require(Permissions.PurchaseOrdersCreate);
        var s = await SettingsAsync(cancellationToken);
        await ResolveAsync(request, cancellationToken);
        lock (Store.Gate)
        {
            var po = Find(id);
            CheckVersion(po, request.RowVersion);
            po.EnsureEditable();
            Apply(po, request);
            Store.Touch(po, Me);
            return ToDto(po, s);
        }
    }

    public Task DeleteAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        Require(Permissions.PurchaseOrdersCreate);
        lock (Store.Gate)
        {
            var po = Find(id);
            CheckVersion(po, rowVersion);
            PurchaseOrderWorkflow.Instance.EnsureAllowed(po.Status, DocumentActions.Delete);
            if (po.SubmittedAt is not null || po.CreatedBy != Me)
                throw new AppException(ErrorCodes.InvalidTransition, "Only a draft that was never submitted can be deleted, by its creator.");
            Store.PurchaseOrders.Remove(po);
        }
        return Task.CompletedTask;
    }

    public async Task<PurchaseOrderDto> SubmitAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        Require(Permissions.PurchaseOrdersCreate);
        var s = await SettingsAsync(cancellationToken);
        return Change(id, rowVersion, s, po => po.Submit(Me, Store.UtcNow, s.PoApprovalThreshold));
    }

    public async Task<PurchaseOrderDto> ApproveAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        Require(Permissions.PurchaseOrdersApprove);
        var s = await SettingsAsync(cancellationToken);
        return Change(id, rowVersion, s, po => po.Approve(Me, Store.UtcNow));
    }

    public async Task<PurchaseOrderDto> RejectAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        Require(Permissions.PurchaseOrdersApprove);
        var s = await SettingsAsync(cancellationToken);
        return Change(id, rowVersion, s, po =>
        {
            po.Reject(Me, Store.UtcNow, reason);
            Store.Rejections[po.PurchaseOrderId] = (Me, Store.UtcNow);
        });
    }

    public async Task<PurchaseOrderDto> CancelAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        Require(Permissions.PurchaseOrdersCreate);
        var s = await SettingsAsync(cancellationToken);
        return Change(id, rowVersion, s, po => po.Cancel(Me, Store.UtcNow, reason));
    }

    public async Task<PurchaseOrderDto> CloseAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        Require(Permissions.PurchaseOrdersApprove);
        var s = await SettingsAsync(cancellationToken);
        return Change(id, rowVersion, s, po => po.Close(Me, Store.UtcNow, reason));
    }

    public async Task<byte[]> GetPdfAsync(int id, CancellationToken cancellationToken = default)
    {
        var dto = await GetAsync(id, cancellationToken);
        var lines = new List<string>
        {
            $"Supplier: {dto.SupplierName} ({dto.SupplierCode})",
            $"Deliver to: {dto.WarehouseName}",
            $"Order date: {Fmt.Date(dto.OrderDate)}    Expected: {Fmt.Date(dto.ExpectedDate)}",
            $"Supplier reference: {dto.SupplierReference ?? "-"}",
            $"Status: {EnumDisplay.Label(dto.Status)}",
            "",
            "Line  SKU         Product                              Qty        Price      Line total",
        };
        lines.AddRange(dto.Lines.Select(l =>
            $"{l.LineNumber,4}  {l.Sku,-10}  {Trim(l.ProductName, 34),-34}  {Fmt.Qty(l.QuantityOrdered),9}  {Fmt.Price(l.UnitPrice),9}  {Fmt.Money(l.LineTotal),12}"));
        lines.Add("");
        lines.Add($"Sub-total {Fmt.Money(dto.SubTotal)}   Discount {Fmt.Money(-dto.DiscountTotal)}   Tax {Fmt.Money(dto.TaxTotal)}");
        lines.Add($"Grand total {dto.CurrencyCode} {Fmt.Money(dto.GrandTotal)}");
        return MockPdf.Build($"Purchase order {dto.PoNumber}", lines);
    }

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    // ---------- helpers ----------

    private PurchaseOrder Find(int id)
    {
        var po = Store.PurchaseOrders.FirstOrDefault(p => p.PurchaseOrderId == id) ?? throw AppException.NotFound();
        RequireScope(po.WarehouseId);
        return po;
    }

    private PurchaseOrderDto Change(int id, byte[] rowVersion, CompanySettingDto s, Action<PurchaseOrder> action)
    {
        lock (Store.Gate)
        {
            var po = Find(id);
            CheckVersion(po, rowVersion);
            action(po);
            Store.Touch(po, Me);
            return ToDto(po, s);
        }
    }

    private async Task ResolveAsync(PurchaseOrderSaveRequest request, CancellationToken ct)
    {
        await ResolveSupplierAsync(request.SupplierId, ct);
        await ResolveProductsAsync(request.Lines.Select(l => l.ProductId), ct);
    }

    /// <summary>Validates (BR-PUR-01/02, field formats) and copies the request onto the draft; totals recalculated.</summary>
    private void Apply(PurchaseOrder po, PurchaseOrderSaveRequest r)
    {
        var errors = new List<FieldError>();
        if (r.SupplierId is not { } supplierId) errors.Add(new(ErrorCodes.ValidationFailed, "supplierId", "Choose a supplier."));
        else if (!Store.Suppliers.ContainsKey(supplierId)) errors.Add(new(ErrorCodes.InactiveReference, "supplierId", "This supplier is inactive or doesn't exist."));
        if (r.WarehouseId is not { } warehouseId) errors.Add(new(ErrorCodes.ValidationFailed, "warehouseId", "Choose the receiving warehouse."));
        else if (Store.Catalog.Warehouse(warehouseId) is null || !User.CanAccessWarehouse(warehouseId))
            errors.Add(new(ErrorCodes.ValidationFailed, "warehouseId", "Choose a warehouse in your scope."));
        var orderDate = r.OrderDate ?? (po.OrderDate == default ? Store.Today : po.OrderDate);
        if (r.ExpectedDate is { } exp && exp < orderDate) errors.Add(new(ErrorCodes.ValidationFailed, "expectedDate", "Can't be before the order date."));
        MaxLength(errors, "supplierReference", r.SupplierReference, 50);
        MaxLength(errors, "notes", r.Notes, 1000);
        if (r.Lines.Count == 0) errors.Add(new(ErrorCodes.ValidationFailed, "lines", "Add at least one line."));
        for (var i = 0; i < r.Lines.Count; i++)
        {
            var l = r.Lines[i];
            if (!Store.Products.TryGetValue(l.ProductId, out var p) || !p.IsActive)
            {
                errors.Add(new(ErrorCodes.InactiveReference, $"lines[{i}].productId", "This product is inactive or doesn't exist."));
                continue;
            }
            if (r.Lines.Take(i).Any(x => x.ProductId == l.ProductId))
                errors.Add(new(ErrorCodes.ValidationFailed, $"lines[{i}].productId", $"{p.Sku} is already on this order."));
            ValidateQuantity(errors, $"lines[{i}].quantity", l.Quantity, p.AllowsDecimal);
            if (l.UnitPrice < 0 || decimal.Round(l.UnitPrice, 4) != l.UnitPrice) errors.Add(new(ErrorCodes.ValidationFailed, $"lines[{i}].unitPrice", "0 or more, at most 4 decimals."));
            if (l.DiscountPercent is < 0 or > 100) errors.Add(new(ErrorCodes.ValidationFailed, $"lines[{i}].discountPercent", "Between 0 and 100."));
            if (l.TaxRatePercent is < 0 or > 100) errors.Add(new(ErrorCodes.ValidationFailed, $"lines[{i}].taxRatePercent", "Between 0 and 100."));
        }
        ThrowIfAny(errors);

        po.SupplierId = r.SupplierId!.Value;
        po.WarehouseId = r.WarehouseId!.Value;
        po.OrderDate = orderDate;
        po.ExpectedDate = r.ExpectedDate;
        po.SupplierReference = Clean(r.SupplierReference);
        po.Notes = Clean(r.Notes);
        var existing = po.Items.ToDictionary(i => i.PurchaseOrderItemId);
        po.Items = r.Lines.Select((l, i) =>
        {
            var item = l.PurchaseOrderLineId is { } lineId && existing.TryGetValue(lineId, out var e)
                ? e
                : new PurchaseOrderItem { PurchaseOrderItemId = Store.NextId(), PurchaseOrderId = po.PurchaseOrderId };
            item.LineNumber = (short)(i + 1);
            item.ProductId = l.ProductId;
            item.QuantityOrdered = l.Quantity;
            item.UnitPrice = l.UnitPrice;
            item.DiscountPercent = l.DiscountPercent;
            item.TaxRatePercent = l.TaxRatePercent ?? 0;
            return item;
        }).ToList();
        po.RecalculateTotals();
    }

    private PurchaseOrderListItemDto ToListItem(PurchaseOrder p) => new()
    {
        PurchaseOrderId = p.PurchaseOrderId,
        PoNumber = p.PoNumber,
        Status = p.Status,
        OrderDate = p.OrderDate,
        ExpectedDate = p.ExpectedDate,
        SupplierId = p.SupplierId,
        SupplierName = Store.SupplierInfo(p.SupplierId).Name,
        SupplierReference = p.SupplierReference,
        WarehouseId = p.WarehouseId,
        WarehouseName = Store.WarehouseName(p.WarehouseId),
        LineCount = p.Items.Count,
        GrandTotal = p.GrandTotal,
        ReceivedPercent = Percent(p.Items.Sum(i => Math.Min(i.QuantityReceived, i.QuantityOrdered)), p.Items.Sum(i => i.QuantityOrdered)),
        CreatedByName = MockUsers.NameOf(p.CreatedBy),
    };

    private PurchaseOrderDto ToDto(PurchaseOrder p, CompanySettingDto s)
    {
        var me = Me;
        var supplier = Store.SupplierInfo(p.SupplierId);
        var tolerance = s.ReceiptTolerancePercent;
        Store.Rejections.TryGetValue(p.PurchaseOrderId, out var rejection);
        var rejected = p.Status == PurchaseOrderStatus.Draft && p.RejectedReason is not null;
        var actions = AllowedActions.For(PurchaseOrderWorkflow.Instance, p.Status, User, User.CanAccessWarehouse(p.WarehouseId))
            .Add(DocumentActions.Edit, Permissions.PurchaseOrdersCreate)
            .Add(DocumentActions.Submit, Permissions.PurchaseOrdersCreate)
            .Add(DocumentActions.Approve, Permissions.PurchaseOrdersApprove, () => me != p.CreatedBy && me != p.SubmittedBy)
            .Add(DocumentActions.Reject, Permissions.PurchaseOrdersApprove, () => me != p.CreatedBy && me != p.SubmittedBy)
            .Add(DocumentActions.CreateReceipt, Permissions.GoodsReceiptsPost)
            .Add(DocumentActions.Close, Permissions.PurchaseOrdersApprove)
            .Add(DocumentActions.Cancel, Permissions.PurchaseOrdersCreate, () => p.Items.All(i => i.QuantityReceived == 0))
            .Add(DocumentActions.Delete, Permissions.PurchaseOrdersCreate, () => p.SubmittedAt is null && p.CreatedBy == me)
            .AddExtra(OrderDocumentActions.Print, Permissions.PurchaseOrdersView, () => p.Status != PurchaseOrderStatus.Draft)
            .Build();
        return new PurchaseOrderDto
        {
            PurchaseOrderId = p.PurchaseOrderId,
            PoNumber = p.PoNumber,
            Status = p.Status,
            SupplierId = p.SupplierId,
            SupplierCode = supplier.Code,
            SupplierName = supplier.Name,
            WarehouseId = p.WarehouseId,
            WarehouseCode = Store.WarehouseCode(p.WarehouseId),
            WarehouseName = Store.WarehouseName(p.WarehouseId),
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
            CreatedByName = MockUsers.NameOf(p.CreatedBy),
            SubmittedAt = p.SubmittedAt,
            SubmittedById = p.SubmittedBy,
            SubmittedByName = p.SubmittedBy is null ? null : MockUsers.NameOf(p.SubmittedBy),
            ApprovedAt = p.ApprovedAt,
            ApprovedById = p.ApprovedBy,
            ApprovedByName = p.ApprovedBy is null ? null : MockUsers.NameOf(p.ApprovedBy),
            IsAutoApproved = p.IsAutoApproved,
            RejectedReason = rejected ? p.RejectedReason : null,
            RejectedAt = rejected ? rejection.At : null,
            RejectedByName = rejected ? MockUsers.NameOf(rejection.By) : null,
            CloseReason = p.CloseReason,
            ClosedAt = p.ClosedAt,
            ClosedByName = p.ClosedBy is null ? null : MockUsers.NameOf(p.ClosedBy),
            CancelReason = p.CancelReason,
            CancelledAt = p.CancelledAt,
            CancelledByName = p.CancelledBy is null ? null : MockUsers.NameOf(p.CancelledBy),
            Lines = p.Items.OrderBy(i => i.LineNumber).Select(i =>
            {
                var prod = Store.ProductInfo(i.ProductId);
                return new PurchaseOrderLineDto
                {
                    PurchaseOrderLineId = i.PurchaseOrderItemId,
                    LineNumber = i.LineNumber,
                    ProductId = i.ProductId,
                    Sku = prod.Sku,
                    ProductName = prod.Name,
                    UnitCode = prod.Unit,
                    AllowsDecimal = prod.AllowsDecimal,
                    QuantityOrdered = i.QuantityOrdered,
                    QuantityReceived = i.QuantityReceived,
                    QuantityOutstanding = Math.Max(0, i.QuantityOrdered - i.QuantityReceived),
                    MaxReceivableQuantity = MaxReceivable(i, tolerance),
                    UnitPrice = i.UnitPrice,
                    DiscountPercent = i.DiscountPercent,
                    TaxRatePercent = i.TaxRatePercent,
                    GrossAmount = i.GrossAmount,
                    DiscountAmount = i.DiscountAmount,
                    TaxAmount = i.TaxAmount,
                    LineTotal = i.LineTotal,
                };
            }).ToList(),
            Receipts = Store.Receipts.Where(r => r.PurchaseOrderId == p.PurchaseOrderId)
                .OrderByDescending(r => r.PostedAt ?? r.CreatedAt)
                .Select(r => new GoodsReceiptSummaryDto
                {
                    GoodsReceiptId = r.GoodsReceiptId,
                    GrnNumber = r.GrnNumber,
                    Status = r.Status,
                    Date = r.PostedAt ?? r.CreatedAt,
                    LineCount = r.Items.Count,
                    TotalQuantity = r.Items.Sum(i => i.QuantityReceived),
                    LinesSummary = LinesSummary(r.Items.Select(i => (Store.ProductInfo(i.ProductId).Sku, i.QuantityReceived)).ToList()),
                    ReceivedByName = MockUsers.NameOf(r.PostedBy ?? r.CreatedBy),
                }).ToList(),
            AllowedActions = actions,
            RowVersion = p.RowVersion,
        };
    }

    /// <summary>BR-PUR-07: ordered × (1 + tolerance %) − received, not below 0, 4 decimals.</summary>
    public static decimal MaxReceivable(PurchaseOrderItem item, decimal tolerancePercent) =>
        Math.Max(0, Math.Round(item.QuantityOrdered * (1 + tolerancePercent / 100m), 4, MidpointRounding.ToZero) - item.QuantityReceived);
}
