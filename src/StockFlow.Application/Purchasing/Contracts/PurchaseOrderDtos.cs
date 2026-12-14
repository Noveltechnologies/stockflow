using StockFlow.Application.Common;
using StockFlow.Domain.Enums;

namespace StockFlow.Application.Purchasing.Contracts;

/// <summary>Work-queue tabs of the purchase order list (S-29); the value is the URL/query value (<c>?tab=awaiting-approval</c>).</summary>
public static class PurchaseOrderTabs
{
    /// <summary>Every status (default when the tab is empty or unknown).</summary>
    public const string All = "all";
    /// <summary>Status Draft.</summary>
    public const string Drafts = "drafts";
    /// <summary>Status Submitted.</summary>
    public const string AwaitingApproval = "awaiting-approval";
    /// <summary>Status Approved or Partially Received.</summary>
    public const string OpenForReceipt = "open-for-receipt";
    /// <summary>Status Closed or Cancelled.</summary>
    public const string ClosedAndCancelled = "closed";

    public static readonly IReadOnlyList<string> Values = [All, Drafts, AwaitingApproval, OpenForReceipt, ClosedAndCancelled];

    /// <summary>Statuses a tab shows; null = no status restriction.</summary>
    public static IReadOnlyList<PurchaseOrderStatus>? StatusesFor(string? tab) => tab switch
    {
        Drafts => [PurchaseOrderStatus.Draft],
        AwaitingApproval => [PurchaseOrderStatus.Submitted],
        OpenForReceipt => [PurchaseOrderStatus.Approved, PurchaseOrderStatus.PartiallyReceived],
        ClosedAndCancelled => [PurchaseOrderStatus.Closed, PurchaseOrderStatus.Cancelled],
        _ => null,
    };
}

/// <summary>
/// GET /purchase-orders filters (bind with [FromQuery]; paging/sort/search come from <see cref="PageRequest"/>).
/// Search matches PO number and supplier reference. Dates filter the order date (business dates, inclusive).
/// </summary>
public sealed record PurchaseOrderFilter
{
    /// <summary>One of <see cref="PurchaseOrderTabs"/>; combined with <see cref="Status"/> (AND).</summary>
    public string? Tab { get; init; }
    public PurchaseOrderStatus? Status { get; init; }
    public int? SupplierId { get; init; }
    public int? WarehouseId { get; init; }
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
}

/// <summary>Row of the purchase order list. Sort fields = these property names (case-insensitive); default sort -OrderDate, -PoNumber.</summary>
public sealed record PurchaseOrderListItemDto
{
    public int PurchaseOrderId { get; init; }
    public string PoNumber { get; init; } = "";
    public PurchaseOrderStatus Status { get; init; }
    public DateOnly OrderDate { get; init; }
    public DateOnly? ExpectedDate { get; init; }
    public int SupplierId { get; init; }
    public string SupplierName { get; init; } = "";
    public string? SupplierReference { get; init; }
    public int WarehouseId { get; init; }
    public string WarehouseName { get; init; } = "";
    public int LineCount { get; init; }
    public decimal GrandTotal { get; init; }
    /// <summary>Σ min(received, ordered) / Σ ordered × 100, 0–100, rounded to 0 decimals.</summary>
    public decimal ReceivedPercent { get; init; }
    public string CreatedByName { get; init; } = "";
}

/// <summary>One line of a purchase order with its receipt progress.</summary>
public sealed record PurchaseOrderLineDto
{
    public int PurchaseOrderLineId { get; init; }
    public short LineNumber { get; init; }
    public int ProductId { get; init; }
    public string Sku { get; init; } = "";
    public string ProductName { get; init; } = "";
    public string UnitCode { get; init; } = "";
    public bool AllowsDecimal { get; init; }
    public decimal QuantityOrdered { get; init; }
    /// <summary>Received by posted (not reversed) goods receipts.</summary>
    public decimal QuantityReceived { get; init; }
    /// <summary>max(0, ordered − received).</summary>
    public decimal QuantityOutstanding { get; init; }
    /// <summary>What a new receipt may still take on this line: ordered × (1 + tolerance %) − received, ≥ 0 (BR-PUR-07).</summary>
    public decimal MaxReceivableQuantity { get; init; }
    public decimal UnitPrice { get; init; }
    public decimal DiscountPercent { get; init; }
    public decimal TaxRatePercent { get; init; }
    public decimal GrossAmount { get; init; }
    public decimal DiscountAmount { get; init; }
    public decimal TaxAmount { get; init; }
    public decimal LineTotal { get; init; }
}

/// <summary>A goods receipt as listed on its purchase order (Receipts tab).</summary>
public sealed record GoodsReceiptSummaryDto
{
    public int GoodsReceiptId { get; init; }
    public string GrnNumber { get; init; } = "";
    public PostedDocumentStatus Status { get; init; }
    /// <summary>PostedAt for posted/reversed receipts, else CreatedAt (UTC).</summary>
    public DateTime Date { get; init; }
    public int LineCount { get; init; }
    public decimal TotalQuantity { get; init; }
    /// <summary>"SKU-2201 × 6,000" for one line, "2 lines · 920 units" otherwise (display text from the server).</summary>
    public string LinesSummary { get; init; } = "";
    /// <summary>Poster when posted, else the creator.</summary>
    public string ReceivedByName { get; init; } = "";
}

/// <summary>
/// GET /purchase-orders/{id}: header, totals, people and times, lines with ordered/received/outstanding, its goods
/// receipts, <see cref="AllowedActions"/> (U1) and <see cref="RowVersion"/> (send back on every update/action).
/// </summary>
public sealed record PurchaseOrderDto : IHasAllowedActions
{
    public int PurchaseOrderId { get; init; }
    public string PoNumber { get; init; } = "";
    public PurchaseOrderStatus Status { get; init; }

    public int SupplierId { get; init; }
    public string SupplierCode { get; init; } = "";
    public string SupplierName { get; init; } = "";
    public int WarehouseId { get; init; }
    public string WarehouseCode { get; init; } = "";
    public string WarehouseName { get; init; } = "";

    public DateOnly OrderDate { get; init; }
    public DateOnly? ExpectedDate { get; init; }
    public string? SupplierReference { get; init; }
    public string? Notes { get; init; }

    public decimal SubTotal { get; init; }
    public decimal DiscountTotal { get; init; }
    public decimal TaxTotal { get; init; }
    public decimal GrandTotal { get; init; }
    /// <summary>Company currency (Settings), for display.</summary>
    public string CurrencyCode { get; init; } = "";
    /// <summary>Settings.PoApprovalThreshold at read time (for the "Orders above … need approval" hint).</summary>
    public decimal ApprovalThreshold { get; init; }
    /// <summary>Settings.ReceiptTolerancePercent at read time (receipt form hint).</summary>
    public decimal ReceiptTolerancePercent { get; init; }

    public DateTime CreatedAt { get; init; }
    public Guid CreatedById { get; init; }
    public string CreatedByName { get; init; } = "";
    public DateTime? SubmittedAt { get; init; }
    public Guid? SubmittedById { get; init; }
    public string? SubmittedByName { get; init; }
    public DateTime? ApprovedAt { get; init; }
    public Guid? ApprovedById { get; init; }
    public string? ApprovedByName { get; init; }
    /// <summary>Approved automatically on submit (grand total ≤ threshold, BR-PUR-04).</summary>
    public bool IsAutoApproved { get; init; }

    /// <summary>Set while a rejected PO is back in Draft (cleared on the next submit). Shown in the rejection banner.</summary>
    public string? RejectedReason { get; init; }
    /// <summary>Who rejected and when: from the latest "Reject" audit entry (no columns on the table). Null when not rejected.</summary>
    public DateTime? RejectedAt { get; init; }
    public string? RejectedByName { get; init; }

    public string? CloseReason { get; init; }
    public DateTime? ClosedAt { get; init; }
    public string? ClosedByName { get; init; }
    public string? CancelReason { get; init; }
    public DateTime? CancelledAt { get; init; }
    public string? CancelledByName { get; init; }

    public IReadOnlyList<PurchaseOrderLineDto> Lines { get; init; } = [];
    /// <summary>All goods receipts of the order (drafts included), newest first.</summary>
    public IReadOnlyList<GoodsReceiptSummaryDto> Receipts { get; init; } = [];

    /// <summary>See docs/architecture/orders-contracts.md: edit, delete, submit, approve, reject, cancel, close, createReceipt, print.</summary>
    public IReadOnlyList<string> AllowedActions { get; init; } = [];
    public byte[] RowVersion { get; init; } = [];
}

/// <summary>One line of <see cref="PurchaseOrderSaveRequest"/>.</summary>
public sealed record PurchaseOrderLineRequest
{
    /// <summary>Existing line id when updating; null for a new line. Lines missing from an update are removed.</summary>
    public int? PurchaseOrderLineId { get; init; }
    public int ProductId { get; init; }
    public decimal Quantity { get; init; }
    public decimal UnitPrice { get; init; }
    public decimal DiscountPercent { get; init; }
    /// <summary>Null = Settings.DefaultTaxRatePercent (BR-PUR-02).</summary>
    public decimal? TaxRatePercent { get; init; }
}

/// <summary>
/// POST /purchase-orders and PUT /purchase-orders/{id} (Draft only). Totals are computed by the server (BR-GEN-08).
/// Field names for validation errors: supplierId, warehouseId, orderDate, expectedDate, supplierReference, notes,
/// lines, lines[i].productId, lines[i].quantity, lines[i].unitPrice, lines[i].discountPercent, lines[i].taxRatePercent.
/// </summary>
public sealed record PurchaseOrderSaveRequest
{
    public int? SupplierId { get; init; }
    public int? WarehouseId { get; init; }
    /// <summary>Defaults to today's business date when null.</summary>
    public DateOnly? OrderDate { get; init; }
    public DateOnly? ExpectedDate { get; init; }
    /// <summary>Up to 50 characters.</summary>
    public string? SupplierReference { get; init; }
    /// <summary>Up to 1000 characters.</summary>
    public string? Notes { get; init; }
    public IReadOnlyList<PurchaseOrderLineRequest> Lines { get; init; } = [];
    /// <summary>Required on update (409 version_conflict when stale); ignored on create.</summary>
    public byte[]? RowVersion { get; init; }
}
