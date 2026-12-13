using StockFlow.Domain.Catalog;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Workflows;

namespace StockFlow.Domain.Inventory;

/// <summary>inventory.StockAdjustment. Status changes only through the behaviour methods (02-workflows.md).</summary>
public class StockAdjustment : VersionedEntity
{
    private static Workflow<AdjustmentStatus> Flow => AdjustmentWorkflow.Instance;

    public int StockAdjustmentId { get; set; }
    public string AdjustmentNumber { get; set; } = "";
    public int WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    public AdjustmentReason Reason { get; set; }
    /// <summary>Required when Reason = Other (BR-ADJ-01).</summary>
    public string? Notes { get; set; }
    public AdjustmentStatus Status { get; private set; } = AdjustmentStatus.Draft;
    public DateTime? SubmittedAt { get; private set; }
    public Guid? SubmittedBy { get; private set; }
    public DateTime? ApprovedAt { get; private set; }
    public Guid? ApprovedBy { get; private set; }
    public DateTime? PostedAt { get; private set; }
    public string? RejectedReason { get; private set; }
    public DateTime? CancelledAt { get; private set; }
    public Guid? CancelledBy { get; private set; }
    public DateTime? ReversedAt { get; private set; }
    public Guid? ReversedBy { get; private set; }
    public string? ReverseReason { get; private set; }
    public List<StockAdjustmentItem> Items { get; set; } = [];

    public void EnsureEditable() => Flow.EnsureAllowed(Status, DocumentActions.Edit);

    /// <summary>Submit: Posted when no approval is needed (BR-ADJ-03), else Submitted. The posting itself is done by the posting service.</summary>
    public void Submit(Guid userId, DateTime now, bool requiresApproval)
    {
        Flow.EnsureAllowed(Status, DocumentActions.Submit);
        SubmittedAt = now;
        SubmittedBy = userId;
        RejectedReason = null;
        if (requiresApproval)
        {
            Status = AdjustmentStatus.Submitted;
        }
        else
        {
            Status = AdjustmentStatus.Posted;
            PostedAt = now;
        }
    }

    /// <summary>Approve → Posted. Approver cannot be the creator or submitter (BR-ADJ-04, BR-GEN-05).</summary>
    public void Approve(Guid userId, DateTime now)
    {
        Flow.EnsureAllowed(Status, DocumentActions.Approve);
        if (userId == CreatedBy || userId == SubmittedBy) throw DomainException.SelfApproval(Flow.DocumentType);
        ApprovedAt = now;
        ApprovedBy = userId;
        Status = AdjustmentStatus.Posted;
        PostedAt = now;
    }

    public void Reject(Guid userId, DateTime now, string? reason)
    {
        Flow.EnsureAllowed(Status, DocumentActions.Reject);
        if (userId == CreatedBy || userId == SubmittedBy) throw DomainException.SelfApproval(Flow.DocumentType);
        RejectedReason = Guard.Reason(reason);
        Status = AdjustmentStatus.Draft;
    }

    public void Reverse(Guid userId, DateTime now, string? reason)
    {
        Flow.EnsureAllowed(Status, DocumentActions.Reverse);
        ReverseReason = Guard.Reason(reason);
        ReversedAt = now;
        ReversedBy = userId;
        Status = AdjustmentStatus.Reversed;
    }

    public void Cancel(Guid userId, DateTime now)
    {
        Flow.EnsureAllowed(Status, DocumentActions.Cancel);
        CancelledAt = now;
        CancelledBy = userId;
        Status = AdjustmentStatus.Cancelled;
    }

    /// <summary>Test/seed helper: put the document in a status without running the workflow.</summary>
    internal void ForceStatus(AdjustmentStatus status) => Status = status;
}

/// <summary>inventory.StockAdjustmentItem — counted quantity or signed change (BR-ADJ-02).</summary>
public class StockAdjustmentItem : AuditableEntity
{
    public int StockAdjustmentItemId { get; set; }
    public int StockAdjustmentId { get; set; }
    public int ProductId { get; set; }
    public Product? Product { get; set; }
    public AdjustmentLineMode Mode { get; set; }
    /// <summary>≥ 0, required in Counted mode.</summary>
    public decimal? CountedQuantity { get; set; }
    /// <summary>≠ 0, required in Change mode.</summary>
    public decimal? QuantityChange { get; set; }
    public decimal? OnHandAtSubmit { get; set; }
    /// <summary>Set at posting.</summary>
    public decimal? PostedQuantityChange { get; set; }
    public decimal? UnitCost { get; set; }
}
