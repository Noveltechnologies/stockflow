using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Documents;
using StockFlow.Application.Inventory.Posting;
using StockFlow.Application.Numbering;
using StockFlow.Application.Orders;
using StockFlow.Application.Purchasing;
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
/// Sales orders (M7-02; BR-SAL-01..04, 07, 08; AT-03). Confirm reserves every line through
/// <see cref="IPostingService.ReserveAsync"/> in one transaction (all or none); cancel and short-close release what
/// is still reserved. <see cref="SalesOrderItem.QuantityReserved"/> is maintained here (posting-engine.md).
/// </summary>
public sealed class SalesOrderService(
    IStockFlowDbContext db,
    ICurrentUser user,
    IAuthorizationGuard guard,
    IAuditWriter audit,
    IDocumentNumberService numbers,
    IBusinessClock clock,
    ISettingsService settings,
    IPostingService posting) : ISalesOrderService
{
    public const string EntityType = "SalesOrder";

    public async Task<PagedResult<SalesOrderListItemDto>> ListAsync(SalesOrderFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SalesOrdersView);
        var query = db.SalesOrders.AsNoTracking().InScope(user, s => s.WarehouseId);
        if (SalesOrderTabs.StatusesFor(filter.Tab) is { } statuses) query = query.Where(s => statuses.Contains(s.Status));
        if (filter.Status is { } status) query = query.Where(s => s.Status == status);
        if (filter.CustomerId is { } customerId) query = query.Where(s => s.CustomerId == customerId);
        if (filter.WarehouseId is { } warehouseId) query = query.Where(s => s.WarehouseId == warehouseId);
        if (filter.From is { } from) query = query.Where(s => s.OrderDate >= from);
        if (filter.To is { } to) query = query.Where(s => s.OrderDate <= to);
        if (page.SearchTerm is { } term)
            query = query.Where(s => s.SoNumber.Contains(term) || (s.CustomerReference != null && s.CustomerReference.Contains(term)) || s.Customer!.Name.Contains(term));

        var result = await query.Select(s => new SalesOrderListItemDto
        {
            SalesOrderId = s.SalesOrderId,
            SoNumber = s.SoNumber,
            Status = s.Status,
            OrderDate = s.OrderDate,
            RequestedDate = s.RequestedDate,
            CustomerId = s.CustomerId,
            CustomerName = s.Customer!.Name,
            CustomerReference = s.CustomerReference,
            WarehouseId = s.WarehouseId,
            WarehouseName = s.Warehouse!.Name,
            LineCount = s.Items.Count,
            GrandTotal = s.GrandTotal,
            DispatchedPercent = s.Items.Sum(i => i.QuantityOrdered) == 0 ? 0
                : s.Items.Sum(i => i.QuantityDispatched < i.QuantityOrdered ? i.QuantityDispatched : i.QuantityOrdered) * 100m / s.Items.Sum(i => i.QuantityOrdered),
            CreatedByName = db.Users.Where(u => u.Id == s.CreatedBy).Select(u => u.FullName).FirstOrDefault() ?? "",
        }).ToPagedResultAsync(page, "-OrderDate,-SoNumber", cancellationToken);
        return result.Map(r => r with { DispatchedPercent = Math.Round(Math.Min(100m, r.DispatchedPercent), 0, MidpointRounding.AwayFromZero) });
    }

    public async Task<SalesOrderDto> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SalesOrdersView);
        return await BuildDtoAsync(id, cancellationToken);
    }

    public async Task<SalesOrderDto> CreateAsync(SalesOrderSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SalesOrdersCreate);
        var s = await settings.GetAsync(cancellationToken);
        await ValidateAsync(request, null, cancellationToken);
        var address = request.ShippingAddress ?? await CustomerAddressAsync(request.CustomerId!.Value, cancellationToken); // BR-SAL-02
        ValidateAddress(address);
        var id = await db.ExecuteInTransactionAsync(async ct =>
        {
            var so = new SalesOrder { SoNumber = await numbers.NextAsync(DocumentType.SO, ct) };
            Apply(so, request, address, s.DefaultTaxRatePercent);
            db.SalesOrders.Add(so);
            await db.SaveChangesAsync(ct);
            audit.Write(AuditActions.Create, EntityType, so.SalesOrderId.ToString(), $"{so.SoNumber} created",
                new { so.CustomerId, so.WarehouseId, so.OrderDate, Lines = so.Items.Count, so.GrandTotal });
            await db.SaveChangesAsync(ct);
            return so.SalesOrderId;
        }, cancellationToken);
        return await BuildDtoAsync(id, cancellationToken);
    }

    public async Task<SalesOrderDto> UpdateAsync(int id, SalesOrderSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SalesOrdersCreate);
        var s = await settings.GetAsync(cancellationToken);
        await db.ExecuteInTransactionAsync(async ct =>
        {
            var so = await LoadAsync(id, ct);
            OrderSupport.CheckVersion(db, so, request.RowVersion);
            so.EnsureEditable();
            await ValidateAsync(request, so, ct);
            // Keep the order's (possibly edited) address unless the customer changes and no address is sent.
            var address = request.ShippingAddress
                          ?? (so.CustomerId == request.CustomerId ? AddressOf(so) : await CustomerAddressAsync(request.CustomerId!.Value, ct));
            ValidateAddress(address);

            var keep = PurchaseOrderService.KeptLines(so.Items.Select(i => (i.SalesOrderItemId, i.ProductId, i.LineNumber)),
                request.Lines.Select(l => (l.SalesOrderLineId, l.ProductId)).ToList());
            var removed = so.Items.Where(i => !keep.Contains(i.SalesOrderItemId)).ToList();
            if (removed.Count > 0)
            {
                foreach (var item in removed) so.Items.Remove(item);
                db.SalesOrderItems.RemoveRange(removed);
                await db.SaveChangesAsync(ct);
            }

            Apply(so, request, address, s.DefaultTaxRatePercent);
            db.Entry(so).State = EntityState.Modified;
            audit.WriteUpdate(so, EntityType, so.SalesOrderId.ToString(), $"{so.SoNumber} updated ({so.Items.Count} lines, total {PdfFormat.Money(so.GrandTotal)})");
            await db.SaveChangesAsync(ct);
            return true;
        }, cancellationToken);
        return await BuildDtoAsync(id, cancellationToken);
    }

    public async Task DeleteAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SalesOrdersCreate);
        var so = await LoadAsync(id, cancellationToken);
        OrderSupport.CheckVersion(db, so, rowVersion);
        SalesOrderWorkflow.Instance.EnsureAllowed(so.Status, DocumentActions.Delete);
        if (so.CreatedBy != user.RequireUserId())
            throw new AppException(ErrorCodes.InvalidTransition, "Only the creator can delete a draft sales order.",
                [new FieldError(ErrorCodes.InvalidTransition, "status", EnumDisplay.Label(so.Status))]);
        db.SalesOrderItems.RemoveRange(so.Items);
        db.SalesOrders.Remove(so);
        audit.Write(AuditActions.Delete, EntityType, id.ToString(), $"{so.SoNumber} deleted");
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<SalesOrderDto> ConfirmAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SalesOrdersConfirm);
        await db.ExecuteInTransactionAsync(async ct =>
        {
            var so = await LoadAsync(id, ct);
            OrderSupport.CheckVersion(db, so, rowVersion);
            SalesOrderWorkflow.Instance.EnsureAllowed(so.Status, DocumentActions.Confirm);
            await EnsureReferencesActiveAsync(so, ct);
            so.Confirm(user.RequireUserId(), clock.UtcNow);

            // BR-SAL-03 / AT-03: every line or none; insufficient_stock lists every short line (LineId = SO line id).
            await posting.ReserveAsync(so.Items.OrderBy(i => i.LineNumber)
                .Select(i => new ReservationLine(i.ProductId, so.WarehouseId, i.QuantityOrdered, i.SalesOrderItemId)).ToList(), ct);
            foreach (var item in so.Items) item.QuantityReserved = item.QuantityOrdered;

            audit.Write(AuditActions.Confirm, EntityType, so.SalesOrderId.ToString(), $"{so.SoNumber} confirmed; {so.Items.Count} lines reserved",
                new { Reserved = so.Items.Select(i => new { i.ProductId, i.QuantityReserved }) });
            await db.SaveChangesAsync(ct);
            return true;
        }, cancellationToken);
        return await BuildDtoAsync(id, cancellationToken);
    }

    public async Task<SalesOrderDto> CancelAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SalesOrdersConfirm);
        await db.ExecuteInTransactionAsync(async ct =>
        {
            var so = await LoadAsync(id, ct);
            OrderSupport.CheckVersion(db, so, rowVersion);
            so.Cancel(user.RequireUserId(), clock.UtcNow, reason); // BR-SAL-07: no dispatches
            var released = await ReleaseAllAsync(so, ct);
            audit.Write(AuditActions.Cancel, EntityType, so.SalesOrderId.ToString(), $"{so.SoNumber} cancelled: {so.CancelReason}",
                new { Reason = so.CancelReason, Released = released });
            await db.SaveChangesAsync(ct);
            return true;
        }, cancellationToken);
        return await BuildDtoAsync(id, cancellationToken);
    }

    public async Task<SalesOrderDto> CloseAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SalesOrdersConfirm);
        await db.ExecuteInTransactionAsync(async ct =>
        {
            var so = await LoadAsync(id, ct);
            OrderSupport.CheckVersion(db, so, rowVersion);
            so.Close(user.RequireUserId(), clock.UtcNow, reason); // BR-SAL-08
            var released = await ReleaseAllAsync(so, ct);
            audit.Write(AuditActions.Close, EntityType, so.SalesOrderId.ToString(), $"{so.SoNumber} short-closed: {so.CloseReason}",
                new { Reason = so.CloseReason, Released = released });
            await db.SaveChangesAsync(ct);
            return true;
        }, cancellationToken);
        return await BuildDtoAsync(id, cancellationToken);
    }

    // ------------------------------------------------------------------ helpers

    private async Task<object> ReleaseAllAsync(SalesOrder so, CancellationToken ct)
    {
        var lines = so.Items.Where(i => i.QuantityReserved > 0)
            .Select(i => new ReservationLine(i.ProductId, so.WarehouseId, i.QuantityReserved, i.SalesOrderItemId)).ToList();
        if (lines.Count > 0) await posting.ReleaseAsync(lines, ct);
        foreach (var item in so.Items) item.QuantityReserved = 0;
        return lines.Select(l => new { l.ProductId, l.Quantity }).ToList();
    }

    private async Task<SalesOrder> LoadAsync(int id, CancellationToken ct)
    {
        var so = await db.SalesOrders.Include(s => s.Items).Where(s => s.SalesOrderId == id).FirstOrNotFoundAsync(ct);
        guard.RequireWarehouse(so.WarehouseId);
        return so;
    }

    internal static ShippingAddressDto AddressOf(SalesOrder so) => new()
    {
        AddressLine1 = so.ShipAddressLine1, AddressLine2 = so.ShipAddressLine2, City = so.ShipCity,
        Region = so.ShipRegion, PostalCode = so.ShipPostalCode, Country = so.ShipCountry,
    };

    private async Task<ShippingAddressDto> CustomerAddressAsync(int customerId, CancellationToken ct) =>
        await db.Customers.AsNoTracking().Where(c => c.CustomerId == customerId).Select(c => new ShippingAddressDto
        {
            AddressLine1 = c.ShippingAddressLine1, AddressLine2 = c.ShippingAddressLine2, City = c.ShippingCity,
            Region = c.ShippingRegion, PostalCode = c.ShippingPostalCode, Country = c.ShippingCountry,
        }).FirstOrDefaultAsync(ct) ?? new ShippingAddressDto();

    private static void ValidateAddress(ShippingAddressDto a)
    {
        var v = new OrderValidation();
        v.MaxLength("shippingAddress.addressLine1", a.AddressLine1, "Address line 1", 200);
        v.MaxLength("shippingAddress.addressLine2", a.AddressLine2, "Address line 2", 200);
        v.MaxLength("shippingAddress.city", a.City, "City", 100);
        v.MaxLength("shippingAddress.region", a.Region, "Region", 100);
        v.MaxLength("shippingAddress.postalCode", a.PostalCode, "Postal code", 20);
        v.MaxLength("shippingAddress.country", a.Country, "Country", 100);
        v.ThrowIfAny();
    }

    /// <summary>BR-SAL-01: active customer, active warehouse in scope, line rules as purchasing.</summary>
    private async Task ValidateAsync(SalesOrderSaveRequest r, SalesOrder? existing, CancellationToken ct)
    {
        var v = new OrderValidation();
        if (r.CustomerId is not { } customerId) v.Add("customerId", "Choose a customer.");
        else
        {
            var customer = await db.Customers.AsNoTracking().Where(x => x.CustomerId == customerId).Select(x => new { x.Code, x.IsActive }).FirstOrDefaultAsync(ct);
            if (customer is null) v.Add("customerId", "Choose a customer.");
            else if (!customer.IsActive) v.Inactive("customerId", $"Customer {customer.Code}");
        }
        if (r.WarehouseId is not { } warehouseId) v.Add("warehouseId", "Choose a warehouse.");
        else
        {
            var warehouse = await db.Warehouses.AsNoTracking().Where(x => x.WarehouseId == warehouseId).Select(x => new { x.Code, x.IsActive }).FirstOrDefaultAsync(ct);
            if (warehouse is null || !user.CanAccessWarehouse(warehouseId)) v.Add("warehouseId", "Choose a warehouse in your scope.");
            else if (!warehouse.IsActive) v.Inactive("warehouseId", $"Warehouse {warehouse.Code}");
        }
        var orderDate = r.OrderDate ?? existing?.OrderDate ?? clock.Today;
        if (r.RequestedDate is { } requested && requested < orderDate) v.Add("requestedDate", "The requested date can't be before the order date.");
        v.MaxLength("customerReference", r.CustomerReference, "Customer reference", 50);
        v.MaxLength("notes", r.Notes, "Notes", 1000);
        await OrderSupport.ValidateLinesAsync(db, r.Lines.Select(l =>
            new PricedLineInput(l.SalesOrderLineId, l.ProductId, l.Quantity, l.UnitPrice, l.DiscountPercent, l.TaxRatePercent)).ToList(), v, ct);
        v.ThrowIfAny();
    }

    private void Apply(SalesOrder so, SalesOrderSaveRequest r, ShippingAddressDto address, decimal defaultTax)
    {
        so.CustomerId = r.CustomerId!.Value;
        so.WarehouseId = r.WarehouseId!.Value;
        so.OrderDate = r.OrderDate ?? (so.OrderDate == default ? clock.Today : so.OrderDate);
        so.RequestedDate = r.RequestedDate;
        so.CustomerReference = OrderSupport.Clean(r.CustomerReference);
        so.Notes = OrderSupport.Clean(r.Notes);
        so.ShipAddressLine1 = OrderSupport.Clean(address.AddressLine1);
        so.ShipAddressLine2 = OrderSupport.Clean(address.AddressLine2);
        so.ShipCity = OrderSupport.Clean(address.City);
        so.ShipRegion = OrderSupport.Clean(address.Region);
        so.ShipPostalCode = OrderSupport.Clean(address.PostalCode);
        so.ShipCountry = OrderSupport.Clean(address.Country);
        var existing = so.Items.ToDictionary(i => i.SalesOrderItemId);
        for (var i = 0; i < r.Lines.Count; i++)
        {
            var l = r.Lines[i];
            if (l.SalesOrderLineId is not { } lineId || !existing.TryGetValue(lineId, out var item))
            {
                item = new SalesOrderItem { LineNumber = (short)(i + 1), ProductId = l.ProductId };
                so.Items.Add(item);
            }
            item.QuantityOrdered = l.Quantity;
            item.UnitPrice = l.UnitPrice;
            item.DiscountPercent = l.DiscountPercent;
            item.TaxRatePercent = l.TaxRatePercent ?? defaultTax;
        }
        so.RecalculateTotals();
    }

    private async Task EnsureReferencesActiveAsync(SalesOrder so, CancellationToken ct)
    {
        var v = new OrderValidation();
        var customer = await db.Customers.AsNoTracking().Where(x => x.CustomerId == so.CustomerId).Select(x => new { x.Code, x.IsActive }).FirstAsync(ct);
        if (!customer.IsActive) v.Inactive("customerId", $"Customer {customer.Code}");
        var warehouse = await db.Warehouses.AsNoTracking().Where(x => x.WarehouseId == so.WarehouseId).Select(x => new { x.Code, x.IsActive }).FirstAsync(ct);
        if (!warehouse.IsActive) v.Inactive("warehouseId", $"Warehouse {warehouse.Code}");
        var products = await OrderSupport.ProductsAsync(db, so.Items.Select(i => i.ProductId), ct);
        foreach (var item in so.Items.OrderBy(i => i.LineNumber))
            if (!products[item.ProductId].IsActive) v.Inactive($"lines[{item.LineNumber - 1}].productId", $"Product {products[item.ProductId].Sku}");
        v.ThrowIfAny();
    }

    private async Task<SalesOrderDto> BuildDtoAsync(int id, CancellationToken ct)
    {
        var so = await db.SalesOrders.AsNoTracking()
            .Include(x => x.Customer).Include(x => x.Warehouse)
            .Include(x => x.Items).ThenInclude(i => i.Product!).ThenInclude(p => p.UnitOfMeasure)
            .AsSplitQuery()
            .Where(x => x.SalesOrderId == id).FirstOrNotFoundAsync(ct);
        guard.RequireWarehouse(so.WarehouseId);
        var s = await settings.GetAsync(ct);

        var dispatches = await db.SalesDispatches.AsNoTracking().Where(d => d.SalesOrderId == id)
            .Select(d => new
            {
                d.SalesDispatchId, d.DispatchNumber, d.Status, d.PostedAt, d.CreatedAt, d.PostedBy, d.CreatedBy, d.CarrierReference,
                Lines = d.Items.Select(i => new { i.Product!.Sku, i.QuantityDispatched }).ToList(),
            }).ToListAsync(ct);

        Dictionary<int, decimal>? available = null;
        if (so.Status == SalesOrderStatus.Draft && user.HasPermission(Permissions.InventoryView))
        {
            var productIds = so.Items.Select(i => i.ProductId).ToList();
            available = await db.InventoryBalances.AsNoTracking()
                .Where(b => b.WarehouseId == so.WarehouseId && productIds.Contains(b.ProductId))
                .ToDictionaryAsync(b => b.ProductId, b => b.QuantityOnHand - b.QuantityReserved, ct);
        }

        var names = await OrderSupport.NamesAsync(db,
            [so.CreatedBy, so.ConfirmedBy, so.ClosedBy, so.CancelledBy, .. dispatches.Select(d => (Guid?)(d.PostedBy ?? d.CreatedBy))], ct);

        var me = user.UserId;
        var actions = AllowedActions.For(SalesOrderWorkflow.Instance, so.Status, user, user.CanAccessWarehouse(so.WarehouseId))
            .Add(DocumentActions.Edit, Permissions.SalesOrdersCreate)
            .Add(DocumentActions.Delete, Permissions.SalesOrdersCreate, () => so.CreatedBy == me)
            .Add(DocumentActions.Confirm, Permissions.SalesOrdersConfirm)
            .Add(DocumentActions.Cancel, Permissions.SalesOrdersConfirm, () => so.Items.All(i => i.QuantityDispatched == 0))
            .Add(DocumentActions.Close, Permissions.SalesOrdersConfirm)
            .Add(DocumentActions.CreateDispatch, Permissions.SalesDispatchesPost, () => so.Items.Any(i => i.QuantityReserved > 0))
            .Build();

        return new SalesOrderDto
        {
            SalesOrderId = so.SalesOrderId,
            SoNumber = so.SoNumber,
            Status = so.Status,
            CustomerId = so.CustomerId,
            CustomerCode = so.Customer!.Code,
            CustomerName = so.Customer.Name,
            WarehouseId = so.WarehouseId,
            WarehouseCode = so.Warehouse!.Code,
            WarehouseName = so.Warehouse.Name,
            OrderDate = so.OrderDate,
            RequestedDate = so.RequestedDate,
            CustomerReference = so.CustomerReference,
            ShippingAddress = AddressOf(so),
            Notes = so.Notes,
            SubTotal = so.SubTotal,
            DiscountTotal = so.DiscountTotal,
            TaxTotal = so.TaxTotal,
            GrandTotal = so.GrandTotal,
            CurrencyCode = s.CurrencyCode,
            CreatedAt = so.CreatedAt,
            CreatedById = so.CreatedBy,
            CreatedByName = names.Name(so.CreatedBy),
            ConfirmedAt = so.ConfirmedAt,
            ConfirmedByName = names.Name(so.ConfirmedBy),
            CloseReason = so.CloseReason,
            ClosedAt = so.ClosedAt,
            ClosedByName = names.Name(so.ClosedBy),
            CancelReason = so.CancelReason,
            CancelledAt = so.CancelledAt,
            CancelledByName = names.Name(so.CancelledBy),
            Lines = so.Items.OrderBy(i => i.LineNumber).Select(i => new SalesOrderLineDto
            {
                SalesOrderLineId = i.SalesOrderItemId,
                LineNumber = i.LineNumber,
                ProductId = i.ProductId,
                Sku = i.Product!.Sku,
                ProductName = i.Product.Name,
                UnitCode = i.Product.UnitOfMeasure!.Code,
                AllowsDecimal = i.Product.UnitOfMeasure.AllowsDecimal,
                QuantityOrdered = i.QuantityOrdered,
                QuantityReserved = i.QuantityReserved,
                QuantityDispatched = i.QuantityDispatched,
                QuantityOutstanding = Math.Max(0, i.QuantityOrdered - i.QuantityDispatched),
                Available = available is null ? null : Math.Max(0, available.GetValueOrDefault(i.ProductId)),
                UnitPrice = i.UnitPrice,
                DiscountPercent = i.DiscountPercent,
                TaxRatePercent = i.TaxRatePercent,
                GrossAmount = i.GrossAmount,
                DiscountAmount = i.DiscountAmount,
                TaxAmount = i.TaxAmount,
                LineTotal = i.LineTotal,
            }).ToList(),
            Dispatches = dispatches.OrderByDescending(d => d.PostedAt ?? d.CreatedAt).Select(d => new SalesDispatchSummaryDto
            {
                SalesDispatchId = d.SalesDispatchId,
                DispatchNumber = d.DispatchNumber,
                Status = d.Status,
                Date = d.PostedAt ?? d.CreatedAt,
                LineCount = d.Lines.Count,
                TotalQuantity = d.Lines.Sum(l => l.QuantityDispatched),
                LinesSummary = OrderSupport.LinesSummary(d.Lines.Select(l => (l.Sku, l.QuantityDispatched)).ToList()),
                CarrierReference = d.CarrierReference,
                DispatchedByName = names.Name(d.PostedBy ?? d.CreatedBy),
            }).ToList(),
            AllowedActions = actions,
            RowVersion = so.RowVersion,
        };
    }
}
