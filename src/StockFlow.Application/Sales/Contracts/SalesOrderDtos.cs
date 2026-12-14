using StockFlow.Application.Common;
using StockFlow.Domain.Enums;

namespace StockFlow.Application.Sales.Contracts;

/// <summary>Work-queue tabs of the sales order list (S-34); the value is the URL/query value (<c>?tab=awaiting-dispatch</c>).</summary>
public static class SalesOrderTabs
{
    public const string All = "all";
    /// <summary>Status Draft.</summary>
    public const string Drafts = "drafts";
    /// <summary>"To dispatch": Confirmed or Partially Dispatched.</summary>
    public const string AwaitingDispatch = "awaiting-dispatch";
    /// <summary>Closed or Cancelled.</summary>
    public const string ClosedAndCancelled = "closed";

    public static readonly IReadOnlyList<string> Values = [All, Drafts, AwaitingDispatch, ClosedAndCancelled];

    public static IReadOnlyList<SalesOrderStatus>? StatusesFor(string? tab) => tab switch
    {
        Drafts => [SalesOrderStatus.Draft],
        AwaitingDispatch => [SalesOrderStatus.Confirmed, SalesOrderStatus.PartiallyDispatched],
        ClosedAndCancelled => [SalesOrderStatus.Closed, SalesOrderStatus.Cancelled],
        _ => null,
    };
}

/// <summary>GET /sales-orders filters. Search matches SO number and customer reference. Dates filter the order date.</summary>
public sealed record SalesOrderFilter
{
    /// <summary>One of <see cref="SalesOrderTabs"/>; combined with <see cref="Status"/> (AND).</summary>
    public string? Tab { get; init; }
    public SalesOrderStatus? Status { get; init; }
    public int? CustomerId { get; init; }
    public int? WarehouseId { get; init; }
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
}

/// <summary>Shipping address copied from the customer onto the order (BR-SAL-02); editable in Draft.</summary>
public sealed record ShippingAddressDto
{
    /// <summary>Up to 200 characters each line.</summary>
    public string? AddressLine1 { get; init; }
    public string? AddressLine2 { get; init; }
    /// <summary>Up to 100 characters (city, region, country); postal code up to 20.</summary>
    public string? City { get; init; }
    public string? Region { get; init; }
    public string? PostalCode { get; init; }
    public string? Country { get; init; }

    public bool IsEmpty => string.IsNullOrWhiteSpace(AddressLine1) && string.IsNullOrWhiteSpace(AddressLine2) && string.IsNullOrWhiteSpace(City)
                           && string.IsNullOrWhiteSpace(Region) && string.IsNullOrWhiteSpace(PostalCode) && string.IsNullOrWhiteSpace(Country);
}

/// <summary>Row of the sales order list. Sort fields = property names; default -OrderDate, -SoNumber.</summary>
public sealed record SalesOrderListItemDto
{
    public int SalesOrderId { get; init; }
    public string SoNumber { get; init; } = "";
    public SalesOrderStatus Status { get; init; }
    public DateOnly OrderDate { get; init; }
    public DateOnly? RequestedDate { get; init; }
    public int CustomerId { get; init; }
    public string CustomerName { get; init; } = "";
    public string? CustomerReference { get; init; }
    public int WarehouseId { get; init; }
    public string WarehouseName { get; init; } = "";
    public int LineCount { get; init; }
    public decimal GrandTotal { get; init; }
    /// <summary>Σ dispatched / Σ ordered × 100, 0–100, 0 decimals.</summary>
    public decimal DispatchedPercent { get; init; }
    public string CreatedByName { get; init; } = "";
}

/// <summary>One sales order line with reservation and dispatch progress.</summary>
public sealed record SalesOrderLineDto
{
    public int SalesOrderLineId { get; init; }
    public short LineNumber { get; init; }
    public int ProductId { get; init; }
    public string Sku { get; init; } = "";
    public string ProductName { get; init; } = "";
    public string UnitCode { get; init; } = "";
    public bool AllowsDecimal { get; init; }
    public decimal QuantityOrdered { get; init; }
    /// <summary>Open reservation (reduced by each posted dispatch, released on cancel/close).</summary>
    public decimal QuantityReserved { get; init; }
    public decimal QuantityDispatched { get; init; }
    /// <summary>max(0, ordered − dispatched).</summary>
    public decimal QuantityOutstanding { get; init; }
    /// <summary>Available (on hand − reserved) at the order's warehouse now; filled for Draft orders when the user has Inventory.View, else null.</summary>
    public decimal? Available { get; init; }
    public decimal UnitPrice { get; init; }
    public decimal DiscountPercent { get; init; }
    public decimal TaxRatePercent { get; init; }
    public decimal GrossAmount { get; init; }
    public decimal DiscountAmount { get; init; }
    public decimal TaxAmount { get; init; }
    public decimal LineTotal { get; init; }
}

/// <summary>A dispatch as listed on its sales order (Dispatches tab).</summary>
public sealed record SalesDispatchSummaryDto
{
    public int SalesDispatchId { get; init; }
    public string DispatchNumber { get; init; } = "";
    public PostedDocumentStatus Status { get; init; }
    /// <summary>PostedAt, else CreatedAt (UTC).</summary>
    public DateTime Date { get; init; }
    public int LineCount { get; init; }
    public decimal TotalQuantity { get; init; }
    public string LinesSummary { get; init; } = "";
    public string? CarrierReference { get; init; }
    public string DispatchedByName { get; init; } = "";
}

/// <summary>GET /sales-orders/{id}.</summary>
public sealed record SalesOrderDto : IHasAllowedActions
{
    public int SalesOrderId { get; init; }
    public string SoNumber { get; init; } = "";
    public SalesOrderStatus Status { get; init; }

    public int CustomerId { get; init; }
    public string CustomerCode { get; init; } = "";
    public string CustomerName { get; init; } = "";
    public int WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = "";
    public string WarehouseName { get; init; } = "";

    public DateOnly OrderDate { get; init; }
    public DateOnly? RequestedDate { get; init; }
    public string? CustomerReference { get; init; }
    public ShippingAddressDto ShippingAddress { get; init; } = new();
    public string? Notes { get; init; }

    public decimal SubTotal { get; init; }
    public decimal DiscountTotal { get; init; }
    public decimal TaxTotal { get; init; }
    public decimal GrandTotal { get; init; }
    public string CurrencyCode { get; init; } = "";

    public DateTime CreatedAt { get; init; }
    public Guid CreatedById { get; init; }
    public string CreatedByName { get; init; } = "";
    public DateTime? ConfirmedAt { get; init; }
    public string? ConfirmedByName { get; init; }
    public string? CloseReason { get; init; }
    public DateTime? ClosedAt { get; init; }
    public string? ClosedByName { get; init; }
    public string? CancelReason { get; init; }
    public DateTime? CancelledAt { get; init; }
    public string? CancelledByName { get; init; }

    public IReadOnlyList<SalesOrderLineDto> Lines { get; init; } = [];
    /// <summary>All dispatches of the order (drafts included), newest first.</summary>
    public IReadOnlyList<SalesDispatchSummaryDto> Dispatches { get; init; } = [];

    /// <summary>edit, delete, confirm, cancel, close, createDispatch.</summary>
    public IReadOnlyList<string> AllowedActions { get; init; } = [];
    public byte[] RowVersion { get; init; } = [];
}

/// <summary>One line of <see cref="SalesOrderSaveRequest"/>.</summary>
public sealed record SalesOrderLineRequest
{
    public int? SalesOrderLineId { get; init; }
    public int ProductId { get; init; }
    public decimal Quantity { get; init; }
    public decimal UnitPrice { get; init; }
    public decimal DiscountPercent { get; init; }
    /// <summary>Null = Settings.DefaultTaxRatePercent.</summary>
    public decimal? TaxRatePercent { get; init; }
}

/// <summary>
/// POST /sales-orders and PUT /sales-orders/{id} (Draft only). When <see cref="ShippingAddress"/> is null on create the
/// customer's shipping address is copied. Error fields: customerId, warehouseId, orderDate, requestedDate,
/// customerReference, shippingAddress.addressLine1 …, notes, lines, lines[i].productId, lines[i].quantity, ….
/// </summary>
public sealed record SalesOrderSaveRequest
{
    public int? CustomerId { get; init; }
    public int? WarehouseId { get; init; }
    public DateOnly? OrderDate { get; init; }
    public DateOnly? RequestedDate { get; init; }
    /// <summary>Up to 50 characters.</summary>
    public string? CustomerReference { get; init; }
    public ShippingAddressDto? ShippingAddress { get; init; }
    public string? Notes { get; init; }
    public IReadOnlyList<SalesOrderLineRequest> Lines { get; init; } = [];
    public byte[]? RowVersion { get; init; }
}
