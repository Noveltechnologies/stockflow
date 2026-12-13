using StockFlow.Application.Common;
using StockFlow.Domain.Enums;

namespace StockFlow.Application.Sales.Contracts;

/// <summary>GET /sales-dispatches filters. Search matches dispatch number, SO number and carrier reference.</summary>
public sealed record SalesDispatchFilter
{
    public PostedDocumentStatus? Status { get; init; }
    public int? SalesOrderId { get; init; }
    public int? CustomerId { get; init; }
    public int? WarehouseId { get; init; }
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
}

/// <summary>Row of the dispatch list (S-38). Sort fields = property names; default -Date.</summary>
public sealed record SalesDispatchListItemDto
{
    public int SalesDispatchId { get; init; }
    public string DispatchNumber { get; init; } = "";
    public PostedDocumentStatus Status { get; init; }
    /// <summary>PostedAt, else CreatedAt (UTC).</summary>
    public DateTime Date { get; init; }
    public int SalesOrderId { get; init; }
    public string SoNumber { get; init; } = "";
    public int CustomerId { get; init; }
    public string CustomerName { get; init; } = "";
    public int WarehouseId { get; init; }
    public string WarehouseName { get; init; } = "";
    public string? CarrierReference { get; init; }
    public int LineCount { get; init; }
    public decimal TotalQuantity { get; init; }
    public string DispatchedByName { get; init; } = "";
}

/// <summary>One dispatch line with the SO line's progress (S-37 form, S-38 detail).</summary>
public sealed record SalesDispatchLineDto
{
    /// <summary>0 on a template line.</summary>
    public int SalesDispatchLineId { get; init; }
    public int SalesOrderLineId { get; init; }
    public int ProductId { get; init; }
    public string Sku { get; init; } = "";
    public string ProductName { get; init; } = "";
    public string UnitCode { get; init; } = "";
    public bool AllowsDecimal { get; init; }
    public decimal QuantityOrdered { get; init; }
    /// <summary>Dispatched on the SO line by other posted dispatches.</summary>
    public decimal QuantityDispatchedBefore { get; init; }
    /// <summary>The SO line's open reservation = the most this dispatch may take (BR-SAL-05).</summary>
    public decimal QuantityReservedRemaining { get; init; }
    /// <summary>Quantity on this dispatch (0 on a template line).</summary>
    public decimal QuantityDispatched { get; init; }
    /// <summary>Average cost at posting (COGS, BR-SAL-10). Null until posted, and null for users who may not see cost (only Inventory Managers and administrators: Reversals.Post or Settings.Manage).</summary>
    public decimal? UnitCost { get; init; }
}

/// <summary>GET /sales-dispatches/{id} (and the new-dispatch template).</summary>
public sealed record SalesDispatchDto : IHasAllowedActions
{
    /// <summary>0 for the template of a new dispatch.</summary>
    public int SalesDispatchId { get; init; }
    public string DispatchNumber { get; init; } = "";
    public PostedDocumentStatus Status { get; init; }

    public int SalesOrderId { get; init; }
    public string SoNumber { get; init; } = "";
    public SalesOrderStatus SalesOrderStatus { get; init; }
    public int CustomerId { get; init; }
    public string CustomerName { get; init; } = "";
    public int WarehouseId { get; init; }
    public string WarehouseName { get; init; } = "";
    public ShippingAddressDto ShippingAddress { get; init; } = new();

    /// <summary>Up to 100 characters.</summary>
    public string? CarrierReference { get; init; }
    public string? Notes { get; init; }

    public DateTime CreatedAt { get; init; }
    public string CreatedByName { get; init; } = "";
    public DateTime? PostedAt { get; init; }
    public string? PostedByName { get; init; }
    public DateTime? ReversedAt { get; init; }
    public string? ReversedByName { get; init; }
    public string? ReverseReason { get; init; }
    public int? StockPostingId { get; init; }

    public IReadOnlyList<SalesDispatchLineDto> Lines { get; init; } = [];
    public decimal TotalQuantity { get; init; }

    /// <summary>edit, delete, post, reverse, print.</summary>
    public IReadOnlyList<string> AllowedActions { get; init; } = [];
    public byte[] RowVersion { get; init; } = [];
}

public sealed record SalesDispatchLineRequest
{
    public int SalesOrderLineId { get; init; }
    public decimal Quantity { get; init; }
}

/// <summary>
/// POST /sales-dispatches (SalesOrderId required) and PUT /sales-dispatches/{id} (Draft only). Lines with quantity 0
/// are ignored. Error fields: salesOrderId, carrierReference, notes, lines, lines[{salesOrderLineId}].quantity.
/// </summary>
public sealed record SalesDispatchSaveRequest
{
    public int SalesOrderId { get; init; }
    public string? CarrierReference { get; init; }
    public string? Notes { get; init; }
    public IReadOnlyList<SalesDispatchLineRequest> Lines { get; init; } = [];
    public byte[]? RowVersion { get; init; }
}
