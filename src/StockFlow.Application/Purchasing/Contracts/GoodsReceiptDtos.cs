using StockFlow.Application.Common;
using StockFlow.Domain.Enums;

namespace StockFlow.Application.Purchasing.Contracts;

/// <summary>GET /goods-receipts filters. Search matches GRN number, PO number and supplier delivery note. Dates filter the receipt date.</summary>
public sealed record GoodsReceiptFilter
{
    public PostedDocumentStatus? Status { get; init; }
    public int? PurchaseOrderId { get; init; }
    public int? SupplierId { get; init; }
    public int? WarehouseId { get; init; }
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
}

/// <summary>Row of the goods receipt list (S-33). Sort fields = property names; default -Date.</summary>
public sealed record GoodsReceiptListItemDto
{
    public int GoodsReceiptId { get; init; }
    public string GrnNumber { get; init; } = "";
    public PostedDocumentStatus Status { get; init; }
    /// <summary>PostedAt for posted/reversed receipts, else CreatedAt (UTC).</summary>
    public DateTime Date { get; init; }
    public int PurchaseOrderId { get; init; }
    public string PoNumber { get; init; } = "";
    public int SupplierId { get; init; }
    public string SupplierName { get; init; } = "";
    public int WarehouseId { get; init; }
    public string WarehouseName { get; init; } = "";
    public string? SupplierDeliveryNote { get; init; }
    public int LineCount { get; init; }
    public decimal TotalQuantity { get; init; }
    /// <summary>Poster when posted, else the creator.</summary>
    public string ReceivedByName { get; init; } = "";
}

/// <summary>One goods receipt line, with the PO line's progress for the form (S-32) and detail (S-33).</summary>
public sealed record GoodsReceiptLineDto
{
    /// <summary>0 for a line not yet saved (template from <see cref="IGoodsReceiptService.GetNewAsync"/>).</summary>
    public int GoodsReceiptLineId { get; init; }
    public int PurchaseOrderLineId { get; init; }
    public int ProductId { get; init; }
    public string Sku { get; init; } = "";
    public string ProductName { get; init; } = "";
    public string UnitCode { get; init; } = "";
    public bool AllowsDecimal { get; init; }
    public decimal QuantityOrdered { get; init; }
    /// <summary>Received on the PO line by other posted receipts (excluding this one).</summary>
    public decimal QuantityReceivedBefore { get; init; }
    /// <summary>max(0, ordered − received before).</summary>
    public decimal QuantityOutstanding { get; init; }
    /// <summary>ordered × (1 + tolerance %) − received before, ≥ 0 (BR-PUR-07).</summary>
    public decimal MaxReceivableQuantity { get; init; }
    /// <summary>Quantity on this receipt (0 on a template line).</summary>
    public decimal QuantityReceived { get; init; }
    /// <summary>Net PO price (BR-COST-03).</summary>
    public decimal UnitCost { get; init; }
    /// <summary>round(QuantityReceived × UnitCost, 2).</summary>
    public decimal LineValue { get; init; }
}

/// <summary>GET /goods-receipts/{id} (and the new-receipt template). Lines cover every PO line that is still open, plus the lines on this receipt.</summary>
public sealed record GoodsReceiptDto : IHasAllowedActions
{
    /// <summary>0 for the template of a new receipt.</summary>
    public int GoodsReceiptId { get; init; }
    /// <summary>Empty for the template.</summary>
    public string GrnNumber { get; init; } = "";
    public PostedDocumentStatus Status { get; init; }

    public int PurchaseOrderId { get; init; }
    public string PoNumber { get; init; } = "";
    public PurchaseOrderStatus PurchaseOrderStatus { get; init; }
    public int SupplierId { get; init; }
    public string SupplierName { get; init; } = "";
    public int WarehouseId { get; init; }
    public string WarehouseName { get; init; } = "";

    /// <summary>Up to 50 characters (BR-PUR-12).</summary>
    public string? SupplierDeliveryNote { get; init; }
    /// <summary>Up to 1000 characters (damaged or rejected goods, which are not received).</summary>
    public string? Notes { get; init; }
    public decimal ReceiptTolerancePercent { get; init; }
    public string CurrencyCode { get; init; } = "";

    public DateTime CreatedAt { get; init; }
    public string CreatedByName { get; init; } = "";
    public DateTime? PostedAt { get; init; }
    public string? PostedByName { get; init; }
    public DateTime? ReversedAt { get; init; }
    public string? ReversedByName { get; init; }
    public string? ReverseReason { get; init; }
    /// <summary>The StockPosting written by the post (ledger link), null until posted.</summary>
    public int? StockPostingId { get; init; }

    public IReadOnlyList<GoodsReceiptLineDto> Lines { get; init; } = [];
    public decimal TotalQuantity { get; init; }
    public decimal TotalValue { get; init; }

    /// <summary>edit, delete, post, reverse, print.</summary>
    public IReadOnlyList<string> AllowedActions { get; init; } = [];
    public byte[] RowVersion { get; init; } = [];
}

/// <summary>One line of <see cref="GoodsReceiptSaveRequest"/>; lines with quantity 0 are ignored.</summary>
public sealed record GoodsReceiptLineRequest
{
    public int PurchaseOrderLineId { get; init; }
    public decimal Quantity { get; init; }
}

/// <summary>
/// POST /goods-receipts (PurchaseOrderId required) and PUT /goods-receipts/{id} (Draft only; PurchaseOrderId must
/// not change). Error fields: purchaseOrderId, supplierDeliveryNote, notes, lines, lines[{purchaseOrderLineId}].quantity.
/// </summary>
public sealed record GoodsReceiptSaveRequest
{
    public int PurchaseOrderId { get; init; }
    public string? SupplierDeliveryNote { get; init; }
    public string? Notes { get; init; }
    public IReadOnlyList<GoodsReceiptLineRequest> Lines { get; init; } = [];
    /// <summary>Required on update; ignored on create.</summary>
    public byte[]? RowVersion { get; init; }
}
