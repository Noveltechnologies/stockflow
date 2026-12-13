using StockFlow.Domain.Calculations;
using StockFlow.Domain.Catalog;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Workflows;

namespace StockFlow.Domain.Sales;

/// <summary>sales.SalesOrder. Status changes only through the behaviour methods (02-workflows.md).</summary>
public class SalesOrder : VersionedEntity
{
    private static Workflow<SalesOrderStatus> Flow => SalesOrderWorkflow.Instance;

    public int SalesOrderId { get; set; }
    public string SoNumber { get; set; } = "";
    public int CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public int WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    public SalesOrderStatus Status { get; private set; } = SalesOrderStatus.Draft;
    public DateOnly OrderDate { get; set; }
    public DateOnly? RequestedDate { get; set; }
    public string? CustomerReference { get; set; }
    public string? ShipAddressLine1 { get; set; }
    public string? ShipAddressLine2 { get; set; }
    public string? ShipCity { get; set; }
    public string? ShipRegion { get; set; }
    public string? ShipPostalCode { get; set; }
    public string? ShipCountry { get; set; }
    public decimal SubTotal { get; private set; }
    public decimal DiscountTotal { get; private set; }
    public decimal TaxTotal { get; private set; }
    public decimal GrandTotal { get; private set; }
    public string? Notes { get; set; }
    public DateTime? ConfirmedAt { get; private set; }
    public Guid? ConfirmedBy { get; private set; }
    public DateTime? ClosedAt { get; private set; }
    public Guid? ClosedBy { get; private set; }
    public DateTime? CancelledAt { get; private set; }
    public Guid? CancelledBy { get; private set; }
    public string? CloseReason { get; private set; }
    public string? CancelReason { get; private set; }
    public List<SalesOrderItem> Items { get; set; } = [];

    public void EnsureEditable() => Flow.EnsureAllowed(Status, DocumentActions.Edit);

    public DocumentTotals RecalculateTotals()
    {
        var totals = TotalsCalculator.Totals(Items.Select(i => i.ApplyAmounts()).ToList());
        (SubTotal, DiscountTotal, TaxTotal, GrandTotal) = (totals.SubTotal, totals.DiscountTotal, totals.TaxTotal, totals.GrandTotal);
        return totals;
    }

    /// <summary>Draft → Confirmed. Reservation of every line happens in the same transaction (BR-SAL-03), done by the caller.</summary>
    public void Confirm(Guid userId, DateTime now)
    {
        Flow.EnsureAllowed(Status, DocumentActions.Confirm);
        if (Items.Count == 0) throw DomainException.Validation("items", "Add at least one line.");
        RecalculateTotals();
        ConfirmedAt = now;
        ConfirmedBy = userId;
        Status = SalesOrderStatus.Confirmed;
    }

    /// <summary>From Draft or Confirmed with no dispatches (BR-SAL-07). Caller releases reservations.</summary>
    public void Cancel(Guid userId, DateTime now, string? reason)
    {
        Flow.EnsureAllowed(Status, DocumentActions.Cancel);
        if (Items.Any(i => i.QuantityDispatched > 0))
            throw DomainException.InvalidTransition(Flow.DocumentType, DocumentActions.Cancel, "Partially Dispatched");
        CancelReason = Guard.Reason(reason);
        CancelledAt = now;
        CancelledBy = userId;
        Status = SalesOrderStatus.Cancelled;
    }

    /// <summary>Short-close Partially Dispatched → Closed (BR-SAL-08). Caller releases remaining reservations.</summary>
    public void Close(Guid userId, DateTime now, string? reason)
    {
        Flow.EnsureAllowed(Status, DocumentActions.Close);
        CloseReason = Guard.Reason(reason);
        ClosedAt = now;
        ClosedBy = userId;
        Status = SalesOrderStatus.Closed;
    }

    public void EnsureCanDispatch() => Flow.EnsureAllowed(Status, DocumentActions.CreateDispatch);

    public void EnsureCanReverseDispatch() => Flow.EnsureAllowed(Status, DocumentActions.Reverse);

    /// <summary>After a dispatch posts or reverses (BR-SAL-06, 09).</summary>
    public void RecalculateDispatchStatus()
    {
        if (Status is not (SalesOrderStatus.Confirmed or SalesOrderStatus.PartiallyDispatched or SalesOrderStatus.FullyDispatched))
            throw DomainException.InvalidTransition(Flow.DocumentType, DocumentActions.CreateDispatch, EnumDisplay.Label(Status));
        if (Items.Count > 0 && Items.All(i => i.QuantityDispatched >= i.QuantityOrdered))
            Status = SalesOrderStatus.FullyDispatched;
        else if (Items.Any(i => i.QuantityDispatched > 0))
            Status = SalesOrderStatus.PartiallyDispatched;
        else
            Status = SalesOrderStatus.Confirmed;
    }

    internal void ForceStatus(SalesOrderStatus status) => Status = status;
}

/// <summary>sales.SalesOrderItem. Check QuantityReserved + QuantityDispatched ≤ QuantityOrdered.</summary>
public class SalesOrderItem : AuditableEntity, IPricedLine
{
    public int SalesOrderItemId { get; set; }
    public int SalesOrderId { get; set; }
    public short LineNumber { get; set; }
    public int ProductId { get; set; }
    public Product? Product { get; set; }
    public decimal QuantityOrdered { get; set; }
    public decimal QuantityReserved { get; set; }
    public decimal QuantityDispatched { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal DiscountPercent { get; set; }
    public decimal TaxRatePercent { get; set; }
    public decimal GrossAmount { get; set; }
    public decimal DiscountAmount { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal LineTotal { get; set; }
}

/// <summary>sales.SalesDispatch — Draft → Posted → Reversed.</summary>
public class SalesDispatch : VersionedEntity
{
    private static Workflow<PostedDocumentStatus> Flow => PostedDocumentWorkflow.SalesDispatch;

    public int SalesDispatchId { get; set; }
    public string DispatchNumber { get; set; } = "";
    public int SalesOrderId { get; set; }
    public SalesOrder? SalesOrder { get; set; }
    /// <summary>Equals the SO's warehouse.</summary>
    public int WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    public PostedDocumentStatus Status { get; private set; } = PostedDocumentStatus.Draft;
    public string? CarrierReference { get; set; }
    public string? Notes { get; set; }
    public DateTime? PostedAt { get; private set; }
    public Guid? PostedBy { get; private set; }
    public DateTime? ReversedAt { get; private set; }
    public Guid? ReversedBy { get; private set; }
    public string? ReverseReason { get; private set; }
    public List<SalesDispatchItem> Items { get; set; } = [];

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

/// <summary>sales.SalesDispatchItem.</summary>
public class SalesDispatchItem : AuditableEntity
{
    public int SalesDispatchItemId { get; set; }
    public int SalesDispatchId { get; set; }
    public int SalesOrderItemId { get; set; }
    public SalesOrderItem? SalesOrderItem { get; set; }
    public int ProductId { get; set; }
    public Product? Product { get; set; }
    public decimal QuantityDispatched { get; set; }
    /// <summary>Average cost at posting (COGS, BR-SAL-10).</summary>
    public decimal UnitCost { get; set; }
}
