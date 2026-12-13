using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;

namespace StockFlow.Domain.Workflows;

/// <summary>Action names used by workflows, API action endpoints and the <c>allowedActions</c> list (U1).</summary>
public static class DocumentActions
{
    public const string Edit = "edit";
    public const string Delete = "delete";
    public const string Submit = "submit";
    public const string Approve = "approve";
    public const string Reject = "reject";
    public const string Cancel = "cancel";
    public const string Close = "close";
    public const string Confirm = "confirm";
    public const string Post = "post";
    public const string Reverse = "reverse";
    public const string Dispatch = "dispatch";
    public const string Receive = "receive";
    public const string AcknowledgeVariance = "acknowledgeVariance";
    /// <summary>PO: create a goods receipt against it.</summary>
    public const string CreateReceipt = "createReceipt";
    /// <summary>SO: create a dispatch against it.</summary>
    public const string CreateDispatch = "createDispatch";
}

/// <summary>
/// A state machine transition table: action → statuses it may start from (02-workflows.md). The single source
/// of truth used by entity behaviour methods (which throw invalid_transition) and by allowedActions builders.
/// </summary>
public sealed class Workflow<TStatus> where TStatus : struct, Enum
{
    private readonly Dictionary<string, TStatus[]> _from;

    public Workflow(string documentType, Dictionary<string, TStatus[]> from)
    {
        DocumentType = documentType;
        _from = from;
    }

    public string DocumentType { get; }

    public IEnumerable<string> Actions => _from.Keys;

    public bool IsAllowed(TStatus status, string action) =>
        _from.TryGetValue(action, out var statuses) && statuses.Contains(status);

    /// <summary>Actions the status allows (before permission, scope and creator checks).</summary>
    public IReadOnlyList<string> ActionsFor(TStatus status) =>
        _from.Where(kv => kv.Value.Contains(status)).Select(kv => kv.Key).ToList();

    public void EnsureAllowed(TStatus status, string action)
    {
        if (!IsAllowed(status, action))
            throw DomainException.InvalidTransition(DocumentType, action, EnumDisplay.Label(status));
    }
}

public static class PurchaseOrderWorkflow
{
    public static readonly Workflow<PurchaseOrderStatus> Instance = new("purchase order", new()
    {
        [DocumentActions.Edit] = [PurchaseOrderStatus.Draft],
        [DocumentActions.Delete] = [PurchaseOrderStatus.Draft],
        [DocumentActions.Submit] = [PurchaseOrderStatus.Draft],
        [DocumentActions.Approve] = [PurchaseOrderStatus.Submitted],
        [DocumentActions.Reject] = [PurchaseOrderStatus.Submitted],
        [DocumentActions.Cancel] = [PurchaseOrderStatus.Draft, PurchaseOrderStatus.Submitted, PurchaseOrderStatus.Approved],
        [DocumentActions.Close] = [PurchaseOrderStatus.PartiallyReceived],
        [DocumentActions.CreateReceipt] = [PurchaseOrderStatus.Approved, PurchaseOrderStatus.PartiallyReceived],
        // Reversing one of its goods receipts (PO not Closed, BR-PUR-11).
        [DocumentActions.Reverse] = [PurchaseOrderStatus.PartiallyReceived, PurchaseOrderStatus.FullyReceived],
    });
}

public static class SalesOrderWorkflow
{
    public static readonly Workflow<SalesOrderStatus> Instance = new("sales order", new()
    {
        [DocumentActions.Edit] = [SalesOrderStatus.Draft],
        [DocumentActions.Delete] = [SalesOrderStatus.Draft],
        [DocumentActions.Confirm] = [SalesOrderStatus.Draft],
        [DocumentActions.Cancel] = [SalesOrderStatus.Draft, SalesOrderStatus.Confirmed],
        [DocumentActions.Close] = [SalesOrderStatus.PartiallyDispatched],
        [DocumentActions.CreateDispatch] = [SalesOrderStatus.Confirmed, SalesOrderStatus.PartiallyDispatched],
        // Reversing one of its dispatches (SO not Closed, BR-SAL-09).
        [DocumentActions.Reverse] = [SalesOrderStatus.PartiallyDispatched, SalesOrderStatus.FullyDispatched],
    });
}

public static class TransferWorkflow
{
    public static readonly Workflow<TransferStatus> Instance = new("transfer", new()
    {
        [DocumentActions.Edit] = [TransferStatus.Draft],
        [DocumentActions.Delete] = [TransferStatus.Draft],
        [DocumentActions.Submit] = [TransferStatus.Draft],
        [DocumentActions.Approve] = [TransferStatus.Submitted],
        [DocumentActions.Reject] = [TransferStatus.Submitted],
        [DocumentActions.Dispatch] = [TransferStatus.Approved],
        [DocumentActions.Receive] = [TransferStatus.InTransit],
        [DocumentActions.AcknowledgeVariance] = [TransferStatus.VarianceReview],
        [DocumentActions.Cancel] = [TransferStatus.Draft, TransferStatus.Submitted, TransferStatus.Approved],
    });
}

public static class AdjustmentWorkflow
{
    public static readonly Workflow<AdjustmentStatus> Instance = new("adjustment", new()
    {
        [DocumentActions.Edit] = [AdjustmentStatus.Draft],
        [DocumentActions.Delete] = [AdjustmentStatus.Draft],
        [DocumentActions.Submit] = [AdjustmentStatus.Draft],
        [DocumentActions.Approve] = [AdjustmentStatus.Submitted],
        [DocumentActions.Reject] = [AdjustmentStatus.Submitted],
        [DocumentActions.Reverse] = [AdjustmentStatus.Posted],
        [DocumentActions.Cancel] = [AdjustmentStatus.Draft, AdjustmentStatus.Submitted],
    });
}

/// <summary>Goods receipts and sales dispatches: Draft → Posted → Reversed.</summary>
public static class PostedDocumentWorkflow
{
    public static Workflow<PostedDocumentStatus> For(string documentType) => new(documentType, new()
    {
        [DocumentActions.Edit] = [PostedDocumentStatus.Draft],
        [DocumentActions.Delete] = [PostedDocumentStatus.Draft],
        [DocumentActions.Post] = [PostedDocumentStatus.Draft],
        [DocumentActions.Reverse] = [PostedDocumentStatus.Posted],
    });

    public static readonly Workflow<PostedDocumentStatus> GoodsReceipt = For("goods receipt");
    public static readonly Workflow<PostedDocumentStatus> SalesDispatch = For("dispatch");
}
