using StockFlow.Domain.Calculations;
using StockFlow.Domain.Catalog;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Workflows;

namespace StockFlow.Domain.Purchasing;

/// <summary>purchasing.PurchaseOrder. Status changes only through the behaviour methods (02-workflows.md).</summary>
public class PurchaseOrder : VersionedEntity
{
    private static Workflow<PurchaseOrderStatus> Flow => PurchaseOrderWorkflow.Instance;

    public int PurchaseOrderId { get; set; }
    public string PoNumber { get; set; } = "";
    public int SupplierId { get; set; }
    public Supplier? Supplier { get; set; }
    public int WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    public PurchaseOrderStatus Status { get; private set; } = PurchaseOrderStatus.Draft;
    /// <summary>Business date.</summary>
    public DateOnly OrderDate { get; set; }
    public DateOnly? ExpectedDate { get; set; }
    public string? SupplierReference { get; set; }
    public decimal SubTotal { get; private set; }
    public decimal DiscountTotal { get; private set; }
    public decimal TaxTotal { get; private set; }
    public decimal GrandTotal { get; private set; }
    public string? Notes { get; set; }
    public DateTime? SubmittedAt { get; private set; }
    public Guid? SubmittedBy { get; private set; }
    public DateTime? ApprovedAt { get; private set; }
    public Guid? ApprovedBy { get; private set; }
    public bool IsAutoApproved { get; private set; }
    public string? RejectedReason { get; private set; }
    public string? CloseReason { get; private set; }
    public string? CancelReason { get; private set; }
    public DateTime? ClosedAt { get; private set; }
    public Guid? ClosedBy { get; private set; }
    public DateTime? CancelledAt { get; private set; }
    public Guid? CancelledBy { get; private set; }
    public List<PurchaseOrderItem> Items { get; set; } = [];

    public void EnsureEditable() => Flow.EnsureAllowed(Status, DocumentActions.Edit);

    /// <summary>Recalculates every line's amounts and the header totals (BR-GEN-08).</summary>
    public DocumentTotals RecalculateTotals()
    {
        var totals = TotalsCalculator.Totals(Items.Select(i => i.ApplyAmounts()).ToList());
        (SubTotal, DiscountTotal, TaxTotal, GrandTotal) = (totals.SubTotal, totals.DiscountTotal, totals.TaxTotal, totals.GrandTotal);
        return totals;
    }

    /// <summary>Submit: auto-approved when grand total ≤ threshold, else Submitted (BR-PUR-04). Totals are frozen.</summary>
    public void Submit(Guid userId, DateTime now, decimal approvalThreshold)
    {
        Flow.EnsureAllowed(Status, DocumentActions.Submit);
        if (Items.Count == 0) throw DomainException.Validation("items", "Add at least one line.");
        RecalculateTotals();
        SubmittedAt = now;
        SubmittedBy = userId;
        RejectedReason = null;
        if (GrandTotal <= approvalThreshold)
        {
            Status = PurchaseOrderStatus.Approved;
            IsAutoApproved = true;
            ApprovedAt = now;
            ApprovedBy = userId;
        }
        else
        {
            Status = PurchaseOrderStatus.Submitted;
            IsAutoApproved = false;
        }
    }

    /// <summary>Approver cannot be the creator or submitter (BR-PUR-05).</summary>
    public void Approve(Guid userId, DateTime now)
    {
        Flow.EnsureAllowed(Status, DocumentActions.Approve);
        if (userId == CreatedBy || userId == SubmittedBy) throw DomainException.SelfApproval(Flow.DocumentType);
        ApprovedAt = now;
        ApprovedBy = userId;
        Status = PurchaseOrderStatus.Approved;
    }

    /// <summary>Back to Draft with a mandatory reason (BR-PUR-03).</summary>
    public void Reject(Guid userId, DateTime now, string? reason)
    {
        Flow.EnsureAllowed(Status, DocumentActions.Reject);
        if (userId == CreatedBy || userId == SubmittedBy) throw DomainException.SelfApproval(Flow.DocumentType);
        RejectedReason = Guard.Reason(reason);
        Status = PurchaseOrderStatus.Draft;
    }

    /// <summary>From Draft, Submitted or Approved with no receipts, with a reason (BR-PUR-09).</summary>
    public void Cancel(Guid userId, DateTime now, string? reason)
    {
        Flow.EnsureAllowed(Status, DocumentActions.Cancel);
        if (Items.Any(i => i.QuantityReceived > 0))
            throw DomainException.InvalidTransition(Flow.DocumentType, DocumentActions.Cancel, "Partially Received");
        CancelReason = Guard.Reason(reason);
        CancelledAt = now;
        CancelledBy = userId;
        Status = PurchaseOrderStatus.Cancelled;
    }

    /// <summary>Short-close Partially Received → Closed with a reason (BR-PUR-10).</summary>
    public void Close(Guid userId, DateTime now, string? reason)
    {
        Flow.EnsureAllowed(Status, DocumentActions.Close);
        CloseReason = Guard.Reason(reason);
        ClosedAt = now;
        ClosedBy = userId;
        Status = PurchaseOrderStatus.Closed;
    }

    /// <summary>Goods receipts only in Approved or Partially Received (BR-PUR-06).</summary>
    public void EnsureCanReceive() => Flow.EnsureAllowed(Status, DocumentActions.CreateReceipt);

    /// <summary>Receipt reversal only while the PO is Partially/Fully Received, i.e. not Closed (BR-PUR-11).</summary>
    public void EnsureCanReverseReceipt() => Flow.EnsureAllowed(Status, DocumentActions.Reverse);

    /// <summary>After a receipt posts or reverses: Fully/Partially Received or back to Approved (BR-PUR-08, 11).</summary>
    public void RecalculateReceiptStatus()
    {
        if (Status is not (PurchaseOrderStatus.Approved or PurchaseOrderStatus.PartiallyReceived or PurchaseOrderStatus.FullyReceived))
            throw DomainException.InvalidTransition(Flow.DocumentType, DocumentActions.CreateReceipt, EnumDisplay.Label(Status));
        if (Items.Count > 0 && Items.All(i => i.QuantityReceived >= i.QuantityOrdered))
            Status = PurchaseOrderStatus.FullyReceived;
        else if (Items.Any(i => i.QuantityReceived > 0))
            Status = PurchaseOrderStatus.PartiallyReceived;
        else
            Status = PurchaseOrderStatus.Approved;
    }

    internal void ForceStatus(PurchaseOrderStatus status) => Status = status;
}

/// <summary>purchasing.PurchaseOrderItem.</summary>
public class PurchaseOrderItem : AuditableEntity, IPricedLine
{
    public int PurchaseOrderItemId { get; set; }
    public int PurchaseOrderId { get; set; }
    public short LineNumber { get; set; }
    public int ProductId { get; set; }
    public Product? Product { get; set; }
    public decimal QuantityOrdered { get; set; }
    public decimal QuantityReceived { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal DiscountPercent { get; set; }
    public decimal TaxRatePercent { get; set; }
    public decimal GrossAmount { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal LineTotal { get; set; }

    /// <summary>Receipt unit cost: net price before tax (BR-COST-03).</summary>
    public decimal NetUnitPrice => TotalsCalculator.NetUnitPrice(UnitPrice, DiscountPercent);
}

/// <summary>purchasing.GoodsReceipt — Draft → Posted → Reversed.</summary>
public class GoodsReceipt : VersionedEntity
{
    private static Workflow<PostedDocumentStatus> Flow => PostedDocumentWorkflow.GoodsReceipt;

    public int GoodsReceiptId { get; set; }
    public string GrnNumber { get; set; } = "";
    public int PurchaseOrderId { get; set; }
    public PurchaseOrder? PurchaseOrder { get; set; }
    /// <summary>Equals the PO's warehouse.</summary>
    public int WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    public PostedDocumentStatus Status { get; private set; } = PostedDocumentStatus.Draft;
    public string? SupplierDeliveryNote { get; set; }
    public string? Notes { get; set; }
    public DateTime? PostedAt { get; private set; }
    public Guid? PostedBy { get; private set; }
    public DateTime? ReversedAt { get; private set; }
    public Guid? ReversedBy { get; private set; }
    public string? ReverseReason { get; private set; }
    public List<GoodsReceiptItem> Items { get; set; } = [];

    public void EnsureEditable() => Flow.EnsureAllowed(Status, DocumentActions.Edit);

    public void MarkPosted(Guid userId, DateTime now)
    {
        Flow.EnsureAllowed(Status, DocumentActions.Post);
        PostedAt = now;
        PostedBy = userId;
        Status = PostedDocumentStatus.Posted;
    }

    public void MarkReversed(Guid userId, DateTime now, string? reason)
    {
        Flow.EnsureAllowed(Status, DocumentActions.Reverse);
        ReverseReason = Guard.Reason(reason);
        ReversedAt = now;
        ReversedBy = userId;
        Status = PostedDocumentStatus.Reversed;
    }

    internal void ForceStatus(PostedDocumentStatus status) => Status = status;
}

/// <summary>purchasing.GoodsReceiptItem.</summary>
public class GoodsReceiptItem : AuditableEntity
{
    public int GoodsReceiptItemId { get; set; }
    public int GoodsReceiptId { get; set; }
    public int PurchaseOrderItemId { get; set; }
    public PurchaseOrderItem? PurchaseOrderItem { get; set; }
    public int ProductId { get; set; }
    public Product? Product { get; set; }
    public decimal QuantityReceived { get; set; }
    /// <summary>Net PO price (BR-COST-03).</summary>
    public decimal UnitCost { get; set; }
}
