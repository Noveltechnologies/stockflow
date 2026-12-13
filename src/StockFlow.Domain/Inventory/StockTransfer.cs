using StockFlow.Domain.Catalog;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Workflows;

namespace StockFlow.Domain.Inventory;

/// <summary>inventory.StockTransfer. Status changes only through the behaviour methods (02-workflows.md).</summary>
public class StockTransfer : VersionedEntity
{
    private static Workflow<TransferStatus> Flow => TransferWorkflow.Instance;

    public int StockTransferId { get; set; }
    public string TransferNumber { get; set; } = "";
    public int SourceWarehouseId { get; set; }
    public Warehouse? SourceWarehouse { get; set; }
    public int DestinationWarehouseId { get; set; }
    public Warehouse? DestinationWarehouse { get; set; }
    public TransferStatus Status { get; private set; } = TransferStatus.Draft;
    public string? Notes { get; set; }
    public DateTime? SubmittedAt { get; private set; }
    public Guid? SubmittedBy { get; private set; }
    public DateTime? ApprovedAt { get; private set; }
    public Guid? ApprovedBy { get; private set; }
    public DateTime? DispatchedAt { get; private set; }
    public Guid? DispatchedBy { get; private set; }
    public DateTime? ReceivedAt { get; private set; }
    public Guid? ReceivedBy { get; private set; }
    public DateTime? VarianceAcknowledgedAt { get; private set; }
    public Guid? VarianceAcknowledgedBy { get; private set; }
    public DateTime? CancelledAt { get; private set; }
    public Guid? CancelledBy { get; private set; }
    public string? RejectedReason { get; private set; }
    public string? CancelReason { get; private set; }
    public List<StockTransferItem> Items { get; set; } = [];

    public void EnsureEditable() => Flow.EnsureAllowed(Status, DocumentActions.Edit);

    public void Submit(Guid userId, DateTime now)
    {
        Flow.EnsureAllowed(Status, DocumentActions.Submit);
        if (SourceWarehouseId == DestinationWarehouseId)
            throw DomainException.Validation("destinationWarehouseId", "Destination must differ from the source warehouse.");
        SubmittedAt = now;
        SubmittedBy = userId;
        RejectedReason = null;
        Status = TransferStatus.Submitted;
    }

    /// <summary>Approver is not the requester (BR-TRF-03).</summary>
    public void Approve(Guid userId, DateTime now)
    {
        Flow.EnsureAllowed(Status, DocumentActions.Approve);
        if (userId == CreatedBy || userId == SubmittedBy) throw DomainException.SelfApproval(Flow.DocumentType);
        ApprovedAt = now;
        ApprovedBy = userId;
        Status = TransferStatus.Approved;
    }

    public void Reject(Guid userId, DateTime now, string? reason)
    {
        Flow.EnsureAllowed(Status, DocumentActions.Reject);
        if (userId == CreatedBy || userId == SubmittedBy) throw DomainException.SelfApproval(Flow.DocumentType);
        RejectedReason = Guard.Reason(reason);
        Status = TransferStatus.Draft;
    }

    /// <summary>Called by the posting service after Transfer Out is posted (BR-TRF-04).</summary>
    public void MarkDispatched(Guid userId, DateTime now)
    {
        Flow.EnsureAllowed(Status, DocumentActions.Dispatch);
        DispatchedAt = now;
        DispatchedBy = userId;
        Status = TransferStatus.InTransit;
    }

    /// <summary>Called by the posting service after Transfer In is posted: Received, or Variance Review if short (BR-TRF-06).</summary>
    public void MarkReceived(Guid userId, DateTime now)
    {
        Flow.EnsureAllowed(Status, DocumentActions.Receive);
        ReceivedAt = now;
        ReceivedBy = userId;
        Status = Items.All(i => i.QuantityReceived >= i.QuantityDispatched) ? TransferStatus.Received : TransferStatus.VarianceReview;
    }

    /// <summary>Not the receiver (BR-TRF-07, BR-GEN-05); no stock change.</summary>
    public void AcknowledgeVariance(Guid userId, DateTime now)
    {
        Flow.EnsureAllowed(Status, DocumentActions.AcknowledgeVariance);
        if (userId == ReceivedBy) throw DomainException.SelfApproval(Flow.DocumentType);
        VarianceAcknowledgedAt = now;
        VarianceAcknowledgedBy = userId;
        Status = TransferStatus.Received;
    }

    /// <summary>Only before dispatch (BR-TRF-08).</summary>
    public void Cancel(Guid userId, DateTime now, string? reason)
    {
        Flow.EnsureAllowed(Status, DocumentActions.Cancel);
        CancelReason = Guard.Reason(reason);
        CancelledAt = now;
        CancelledBy = userId;
        Status = TransferStatus.Cancelled;
    }

    internal void ForceStatus(TransferStatus status) => Status = status;
}

/// <summary>inventory.StockTransferItem. Check QuantityReceived ≤ QuantityDispatched ≤ QuantityRequested.</summary>
public class StockTransferItem : AuditableEntity
{
    public int StockTransferItemId { get; set; }
    public int StockTransferId { get; set; }
    public int ProductId { get; set; }
    public Product? Product { get; set; }
    public decimal QuantityRequested { get; set; }
    public decimal QuantityDispatched { get; set; }
    public decimal QuantityReceived { get; set; }
    /// <summary>Set at dispatch.</summary>
    public decimal? UnitCost { get; set; }
    public string? VarianceReason { get; set; }

    public decimal Variance => QuantityDispatched - QuantityReceived;
}
