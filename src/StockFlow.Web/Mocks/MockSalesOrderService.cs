using StockFlow.Application.Common;
using StockFlow.Application.Lookups;
using StockFlow.Application.Sales.Contracts;
using StockFlow.Application.Security;
using StockFlow.Application.Settings;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Sales;
using StockFlow.Domain.Workflows;

namespace StockFlow.Web.Mocks;

/// <summary>In-memory <see cref="ISalesOrderService"/>: confirm reserves every line or none (insufficient_stock lists short lines).</summary>
public sealed class MockSalesOrderService(OrdersMockStore store, ICurrentUser user, ISettingsService settings,
    IProductLookupService products, IPartnerLookupService partners)
    : MockServiceBase(store, user, settings, products, partners), ISalesOrderService
{
    public Task<PagedResult<SalesOrderListItemDto>> ListAsync(SalesOrderFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        Require(Permissions.SalesOrdersView);
        var statuses = SalesOrderTabs.StatusesFor(filter.Tab);
        lock (Store.Gate)
        {
            var rows = Store.SalesOrders
                .Where(s => User.CanAccessWarehouse(s.WarehouseId))
                .Where(s => statuses is null || statuses.Contains(s.Status))
                .Where(s => filter.Status is null || s.Status == filter.Status)
                .Where(s => filter.CustomerId is null || s.CustomerId == filter.CustomerId)
                .Where(s => filter.WarehouseId is null || s.WarehouseId == filter.WarehouseId)
                .Where(s => InRange(s.OrderDate, filter.From, filter.To))
                .Where(s => Matches(page.SearchTerm, s.SoNumber, s.CustomerReference, Store.CustomerInfo(s.CustomerId).Name))
                .Select(s => new SalesOrderListItemDto
                {
                    SalesOrderId = s.SalesOrderId,
                    SoNumber = s.SoNumber,
                    Status = s.Status,
                    OrderDate = s.OrderDate,
                    RequestedDate = s.RequestedDate,
                    CustomerId = s.CustomerId,
                    CustomerName = Store.CustomerInfo(s.CustomerId).Name,
                    CustomerReference = s.CustomerReference,
                    WarehouseId = s.WarehouseId,
                    WarehouseName = Store.WarehouseName(s.WarehouseId),
                    LineCount = s.Items.Count,
                    GrandTotal = s.GrandTotal,
                    DispatchedPercent = Percent(s.Items.Sum(i => Math.Min(i.QuantityDispatched, i.QuantityOrdered)), s.Items.Sum(i => i.QuantityOrdered)),
                    CreatedByName = MockUsers.NameOf(s.CreatedBy),
                })
                .ToList();
            return Task.FromResult(Page(rows, page, r => r.OrderByDescending(x => x.OrderDate).ThenByDescending(x => x.SoNumber)));
        }
    }

    public async Task<SalesOrderDto> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        Require(Permissions.SalesOrdersView);
        var s = await SettingsAsync(cancellationToken);
        lock (Store.Gate) return ToDto(Find(id), s);
    }

    public async Task<SalesOrderDto> CreateAsync(SalesOrderSaveRequest request, CancellationToken cancellationToken = default)
    {
        Require(Permissions.SalesOrdersCreate);
        var s = await SettingsAsync(cancellationToken);
        var customerAddress = await ResolveAsync(request, cancellationToken);
        lock (Store.Gate)
        {
            var so = new SalesOrder
            {
                SalesOrderId = Store.NextId(),
                SoNumber = Store.NextNumber("SO"),
                CreatedAt = Store.UtcNow,
                CreatedBy = Me,
            };
            Apply(so, request, request.ShippingAddress ?? customerAddress);
            Store.SalesOrders.Add(so);
            Store.Touch(so);
            return ToDto(so, s);
        }
    }

    public async Task<SalesOrderDto> UpdateAsync(int id, SalesOrderSaveRequest request, CancellationToken cancellationToken = default)
    {
        Require(Permissions.SalesOrdersCreate);
        var s = await SettingsAsync(cancellationToken);
        var customerAddress = await ResolveAsync(request, cancellationToken);
        lock (Store.Gate)
        {
            var so = Find(id);
            CheckVersion(so, request.RowVersion);
            so.EnsureEditable();
            var address = request.ShippingAddress ?? (so.CustomerId == request.CustomerId ? AddressOf(so) : customerAddress);
            Apply(so, request, address);
            Store.Touch(so, Me);
            return ToDto(so, s);
        }
    }

    public Task DeleteAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        Require(Permissions.SalesOrdersCreate);
        lock (Store.Gate)
        {
            var so = Find(id);
            CheckVersion(so, rowVersion);
            SalesOrderWorkflow.Instance.EnsureAllowed(so.Status, DocumentActions.Delete);
            if (so.CreatedBy != Me) throw new AppException(ErrorCodes.InvalidTransition, "Only the creator can delete a draft.");
            Store.SalesOrders.Remove(so);
        }
        return Task.CompletedTask;
    }

    public async Task<SalesOrderDto> ConfirmAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        Require(Permissions.SalesOrdersConfirm);
        var s = await SettingsAsync(cancellationToken);
        return Change(id, rowVersion, s, so =>
        {
            SalesOrderWorkflow.Instance.EnsureAllowed(so.Status, DocumentActions.Confirm);
            // BR-SAL-03: every line covered at the order's warehouse, or nothing is reserved.
            var shortLines = so.Items
                .Where(i => Store.Available(i.ProductId, so.WarehouseId) < i.QuantityOrdered)
                .Select(i => new InsufficientStockLine(i.ProductId, Store.ProductInfo(i.ProductId).Sku, so.WarehouseId, Store.WarehouseName(so.WarehouseId),
                    Math.Max(0, Store.Available(i.ProductId, so.WarehouseId)), i.QuantityOrdered, i.SalesOrderItemId))
                .ToList();
            if (shortLines.Count > 0) throw AppException.InsufficientStock(shortLines);
            so.Confirm(Me, Store.UtcNow);
            foreach (var i in so.Items) i.QuantityReserved = i.QuantityOrdered;
        });
    }

    public async Task<SalesOrderDto> CancelAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        Require(Permissions.SalesOrdersConfirm);
        var s = await SettingsAsync(cancellationToken);
        return Change(id, rowVersion, s, so =>
        {
            so.Cancel(Me, Store.UtcNow, reason);
            foreach (var i in so.Items) i.QuantityReserved = 0;
        });
    }

    public async Task<SalesOrderDto> CloseAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        Require(Permissions.SalesOrdersConfirm);
        var s = await SettingsAsync(cancellationToken);
        return Change(id, rowVersion, s, so =>
        {
            so.Close(Me, Store.UtcNow, reason);
            foreach (var i in so.Items) i.QuantityReserved = 0;
        });
    }

    // ---------- helpers ----------

    private SalesOrder Find(int id)
    {
        var so = Store.SalesOrders.FirstOrDefault(x => x.SalesOrderId == id) ?? throw AppException.NotFound();
        RequireScope(so.WarehouseId);
        return so;
    }

    private SalesOrderDto Change(int id, byte[] rowVersion, Application.Settings.CompanySettingDto s, Action<SalesOrder> action)
    {
        lock (Store.Gate)
        {
            var so = Find(id);
            CheckVersion(so, rowVersion);
            action(so);
            Store.Touch(so, Me);
            return ToDto(so, s);
        }
    }

    private async Task<ShippingAddressDto?> ResolveAsync(SalesOrderSaveRequest request, CancellationToken ct)
    {
        var address = await ResolveCustomerAsync(request.CustomerId, ct);
        await ResolveProductsAsync(request.Lines.Select(l => l.ProductId), ct);
        return address;
    }

    public static ShippingAddressDto AddressOf(SalesOrder so) => new()
    {
        AddressLine1 = so.ShipAddressLine1, AddressLine2 = so.ShipAddressLine2, City = so.ShipCity,
        Region = so.ShipRegion, PostalCode = so.ShipPostalCode, Country = so.ShipCountry,
    };

    private void Apply(SalesOrder so, SalesOrderSaveRequest r, ShippingAddressDto? address)
    {
        var errors = new List<FieldError>();
        if (r.CustomerId is not { } customerId) errors.Add(new(ErrorCodes.ValidationFailed, "customerId", "Choose a customer."));
        else if (!Store.Customers.ContainsKey(customerId)) errors.Add(new(ErrorCodes.InactiveReference, "customerId", "This customer is inactive or doesn't exist."));
        if (r.WarehouseId is not { } warehouseId) errors.Add(new(ErrorCodes.ValidationFailed, "warehouseId", "Choose a warehouse."));
        else if (Store.Catalog.Warehouse(warehouseId) is null || !User.CanAccessWarehouse(warehouseId))
            errors.Add(new(ErrorCodes.ValidationFailed, "warehouseId", "Choose a warehouse in your scope."));
        var orderDate = r.OrderDate ?? (so.OrderDate == default ? Store.Today : so.OrderDate);
        if (r.RequestedDate is { } req && req < orderDate) errors.Add(new(ErrorCodes.ValidationFailed, "requestedDate", "Can't be before the order date."));
        MaxLength(errors, "customerReference", r.CustomerReference, 50);
        MaxLength(errors, "notes", r.Notes, 1000);
        MaxLength(errors, "shippingAddress.addressLine1", address?.AddressLine1, 200);
        MaxLength(errors, "shippingAddress.addressLine2", address?.AddressLine2, 200);
        MaxLength(errors, "shippingAddress.city", address?.City, 100);
        MaxLength(errors, "shippingAddress.region", address?.Region, 100);
        MaxLength(errors, "shippingAddress.postalCode", address?.PostalCode, 20);
        MaxLength(errors, "shippingAddress.country", address?.Country, 100);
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

        so.CustomerId = r.CustomerId!.Value;
        so.WarehouseId = r.WarehouseId!.Value;
        so.OrderDate = orderDate;
        so.RequestedDate = r.RequestedDate;
        so.CustomerReference = Clean(r.CustomerReference);
        so.Notes = Clean(r.Notes);
        so.ShipAddressLine1 = Clean(address?.AddressLine1);
        so.ShipAddressLine2 = Clean(address?.AddressLine2);
        so.ShipCity = Clean(address?.City);
        so.ShipRegion = Clean(address?.Region);
        so.ShipPostalCode = Clean(address?.PostalCode);
        so.ShipCountry = Clean(address?.Country);
        var existing = so.Items.ToDictionary(i => i.SalesOrderItemId);
        so.Items = r.Lines.Select((l, i) =>
        {
            var item = l.SalesOrderLineId is { } lineId && existing.TryGetValue(lineId, out var e)
                ? e
                : new SalesOrderItem { SalesOrderItemId = Store.NextId(), SalesOrderId = so.SalesOrderId };
            item.LineNumber = (short)(i + 1);
            item.ProductId = l.ProductId;
            item.QuantityOrdered = l.Quantity;
            item.UnitPrice = l.UnitPrice;
            item.DiscountPercent = l.DiscountPercent;
            item.TaxRatePercent = l.TaxRatePercent ?? 0;
            return item;
        }).ToList();
        so.RecalculateTotals();
    }

    private SalesOrderDto ToDto(SalesOrder so, Application.Settings.CompanySettingDto s)
    {
        var me = Me;
        var customer = Store.CustomerInfo(so.CustomerId);
        var showAvailable = so.Status == SalesOrderStatus.Draft && User.HasPermission(Permissions.InventoryView);
        var actions = AllowedActions.For(SalesOrderWorkflow.Instance, so.Status, User, User.CanAccessWarehouse(so.WarehouseId))
            .Add(DocumentActions.Edit, Permissions.SalesOrdersCreate)
            .Add(DocumentActions.Confirm, Permissions.SalesOrdersConfirm)
            .Add(DocumentActions.CreateDispatch, Permissions.SalesDispatchesPost, () => so.Items.Any(i => i.QuantityReserved > 0))
            .Add(DocumentActions.Close, Permissions.SalesOrdersConfirm)
            .Add(DocumentActions.Cancel, Permissions.SalesOrdersConfirm, () => so.Items.All(i => i.QuantityDispatched == 0))
            .Add(DocumentActions.Delete, Permissions.SalesOrdersCreate, () => so.CreatedBy == me)
            .Build();
        return new SalesOrderDto
        {
            SalesOrderId = so.SalesOrderId,
            SoNumber = so.SoNumber,
            Status = so.Status,
            CustomerId = so.CustomerId,
            CustomerCode = customer.Code,
            CustomerName = customer.Name,
            WarehouseId = so.WarehouseId,
            WarehouseCode = Store.WarehouseCode(so.WarehouseId),
            WarehouseName = Store.WarehouseName(so.WarehouseId),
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
            CreatedByName = MockUsers.NameOf(so.CreatedBy),
            ConfirmedAt = so.ConfirmedAt,
            ConfirmedByName = so.ConfirmedBy is null ? null : MockUsers.NameOf(so.ConfirmedBy),
            CloseReason = so.CloseReason,
            ClosedAt = so.ClosedAt,
            ClosedByName = so.ClosedBy is null ? null : MockUsers.NameOf(so.ClosedBy),
            CancelReason = so.CancelReason,
            CancelledAt = so.CancelledAt,
            CancelledByName = so.CancelledBy is null ? null : MockUsers.NameOf(so.CancelledBy),
            Lines = so.Items.OrderBy(i => i.LineNumber).Select(i =>
            {
                var p = Store.ProductInfo(i.ProductId);
                return new SalesOrderLineDto
                {
                    SalesOrderLineId = i.SalesOrderItemId,
                    LineNumber = i.LineNumber,
                    ProductId = i.ProductId,
                    Sku = p.Sku,
                    ProductName = p.Name,
                    UnitCode = p.Unit,
                    AllowsDecimal = p.AllowsDecimal,
                    QuantityOrdered = i.QuantityOrdered,
                    QuantityReserved = i.QuantityReserved,
                    QuantityDispatched = i.QuantityDispatched,
                    QuantityOutstanding = Math.Max(0, i.QuantityOrdered - i.QuantityDispatched),
                    Available = showAvailable ? Math.Max(0, Store.Available(i.ProductId, so.WarehouseId)) : null,
                    UnitPrice = i.UnitPrice,
                    DiscountPercent = i.DiscountPercent,
                    TaxRatePercent = i.TaxRatePercent,
                    GrossAmount = i.GrossAmount,
                    DiscountAmount = i.DiscountAmount,
                    TaxAmount = i.TaxAmount,
                    LineTotal = i.LineTotal,
                };
            }).ToList(),
            Dispatches = Store.Dispatches.Where(d => d.SalesOrderId == so.SalesOrderId)
                .OrderByDescending(d => d.PostedAt ?? d.CreatedAt)
                .Select(d => new SalesDispatchSummaryDto
                {
                    SalesDispatchId = d.SalesDispatchId,
                    DispatchNumber = d.DispatchNumber,
                    Status = d.Status,
                    Date = d.PostedAt ?? d.CreatedAt,
                    LineCount = d.Items.Count,
                    TotalQuantity = d.Items.Sum(i => i.QuantityDispatched),
                    LinesSummary = LinesSummary(d.Items.Select(i => (Store.ProductInfo(i.ProductId).Sku, i.QuantityDispatched)).ToList()),
                    CarrierReference = d.CarrierReference,
                    DispatchedByName = MockUsers.NameOf(d.PostedBy ?? d.CreatedBy),
                }).ToList(),
            AllowedActions = actions,
            RowVersion = so.RowVersion,
        };
    }
}
