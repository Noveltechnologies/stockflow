using StockFlow.Application.Common;
using StockFlow.Application.Lookups;
using StockFlow.Domain.Enums;

namespace StockFlow.Application.Transfers.Contracts;

/// <summary>allowedActions names for transfers (U1). Workflow names equal <see cref="StockFlow.Domain.Workflows.DocumentActions"/>.</summary>
public static class TransferActions
{
    public const string Edit = "edit";
    public const string Delete = "delete";
    public const string Submit = "submit";
    public const string Approve = "approve";
    public const string Reject = "reject";
    public const string Dispatch = "dispatch";
    public const string Receive = "receive";
    /// <summary>Same value as DocumentActions.AcknowledgeVariance (the endpoint is /acknowledge-variance).</summary>
    public const string AcknowledgeVariance = "acknowledgeVariance";
    public const string Cancel = "cancel";
    /// <summary>Not a workflow action: the transfer note PDF can be printed (Approved and later, not Cancelled).</summary>
    public const string Print = "print";

    public static readonly IReadOnlyList<string> All = [Edit, Delete, Submit, Approve, Reject, Dispatch, Receive, AcknowledgeVariance, Cancel, Print];
}

/// <summary>Work-queue tabs of S-26. URL/query value is the slug (<see cref="TransferListTabs"/>).</summary>
public enum TransferListTab
{
    All = 0,
    /// <summary>"To approve": Submitted; the user has Transfers.Approve and is not the requester.</summary>
    AwaitingApproval = 1,
    /// <summary>"To dispatch": Approved, source in scope, the user has Transfers.Dispatch.</summary>
    ToDispatch = 2,
    /// <summary>"To receive": In Transit, destination in scope, the user has Transfers.Receive.</summary>
    InTransit = 3,
    /// <summary>"Variance review": status Variance Review.</summary>
    VarianceReview = 4,
}

public static class TransferListTabs
{
    public const string AllSlug = "all";
    public const string AwaitingApprovalSlug = "awaiting-approval";
    public const string ToDispatchSlug = "to-dispatch";
    public const string InTransitSlug = "in-transit";
    public const string VarianceReviewSlug = "variance-review";

    public static TransferListTab FromSlug(string? slug) => slug?.ToLowerInvariant() switch
    {
        AwaitingApprovalSlug or "to-approve" => TransferListTab.AwaitingApproval,
        ToDispatchSlug => TransferListTab.ToDispatch,
        InTransitSlug or "to-receive" => TransferListTab.InTransit,
        VarianceReviewSlug => TransferListTab.VarianceReview,
        _ => TransferListTab.All,
    };

    public static string? ToSlug(TransferListTab tab) => tab switch
    {
        TransferListTab.AwaitingApproval => AwaitingApprovalSlug,
        TransferListTab.ToDispatch => ToDispatchSlug,
        TransferListTab.InTransit => InTransitSlug,
        TransferListTab.VarianceReview => VarianceReviewSlug,
        _ => null,
    };
}

/// <summary>List filter (bind with [FromQuery]). WarehouseId matches source or destination; dates are business dates of creation.</summary>
public sealed record TransferFilter
{
    public TransferListTab Tab { get; init; }
    public int? SourceWarehouseId { get; init; }
    public int? DestinationWarehouseId { get; init; }
    public TransferStatus? Status { get; init; }
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
}

/// <summary>S-26 row.</summary>
public sealed record TransferListItemDto(
    int StockTransferId,
    string TransferNumber,
    DateTime CreatedAt,
    int SourceWarehouseId,
    string SourceWarehouseName,
    int DestinationWarehouseId,
    string DestinationWarehouseName,
    int LineCount,
    TransferStatus Status,
    string RequestedByName);

/// <summary>S-28 detail and the form's load model (U1 allowedActions, rowVersion).</summary>
public sealed record TransferDto : IHasAllowedActions
{
    public int StockTransferId { get; init; }
    public string TransferNumber { get; init; } = "";
    public WarehouseRefDto Source { get; init; } = new(0, "", "");
    public WarehouseRefDto Destination { get; init; } = new(0, "", "");
    public TransferStatus Status { get; init; }
    public string? Notes { get; init; }

    /// <summary>Created = requested.</summary>
    public DateTime CreatedAt { get; init; }
    public string RequestedByName { get; init; } = "";
    public DateTime? SubmittedAt { get; init; }
    public string? SubmittedByName { get; init; }
    public DateTime? ApprovedAt { get; init; }
    public string? ApprovedByName { get; init; }
    public DateTime? DispatchedAt { get; init; }
    public string? DispatchedByName { get; init; }
    public DateTime? ReceivedAt { get; init; }
    public string? ReceivedByName { get; init; }
    public DateTime? VarianceAcknowledgedAt { get; init; }
    public string? VarianceAcknowledgedByName { get; init; }
    public DateTime? CancelledAt { get; init; }
    public string? CancelledByName { get; init; }
    public string? CancelReason { get; init; }
    /// <summary>Set while a rejected Draft has not been resubmitted.</summary>
    public string? RejectedReason { get; init; }
    /// <summary>From the latest reject audit entry (no column).</summary>
    public string? RejectedByName { get; init; }
    public DateTime? RejectedAt { get; init; }

    public IReadOnlyList<TransferLineDto> Lines { get; init; } = [];
    /// <summary>True when any line has a shortfall (Variance Review, or Received after acknowledgement).</summary>
    public bool HasVariance { get; init; }

    public IReadOnlyList<string> AllowedActions { get; init; } = [];
    public byte[] RowVersion { get; init; } = [];
}

/// <summary>One transfer line (inventory.StockTransferItem plus display data).</summary>
public sealed record TransferLineDto
{
    public int StockTransferItemId { get; init; }
    public int ProductId { get; init; }
    public string Sku { get; init; } = "";
    public string ProductName { get; init; } = "";
    public string UnitCode { get; init; } = "";
    public bool AllowsDecimal { get; init; }
    public decimal QuantityRequested { get; init; }
    /// <summary>0 until dispatched.</summary>
    public decimal QuantityDispatched { get; init; }
    /// <summary>0 until received.</summary>
    public decimal QuantityReceived { get; init; }
    /// <summary>Requested − dispatched once dispatched (dropped remainder), else 0.</summary>
    public decimal QuantityDropped { get; init; }
    /// <summary>Dispatched − received once received, else 0.</summary>
    public decimal Variance { get; init; }
    public string? VarianceReason { get; init; }
    /// <summary>Average cost written at dispatch (null before).</summary>
    public decimal? UnitCost { get; init; }
    /// <summary>Available (on hand − reserved) at the source now; filled while the transfer is not yet dispatched and the user may see source stock.</summary>
    public decimal? AvailableAtSource { get; init; }
}

/// <summary>Create/update body. RowVersion required on update.</summary>
public sealed record TransferSaveRequest
{
    public int SourceWarehouseId { get; init; }
    public int DestinationWarehouseId { get; init; }
    /// <summary>Up to 1000 characters.</summary>
    public string? Notes { get; init; }
    public IReadOnlyList<TransferLineRequest> Lines { get; init; } = [];
    public byte[]? RowVersion { get; init; }
}

/// <summary>One line per product; quantity &gt; 0 (BR-TRF-02, BR-GEN-07).</summary>
public sealed record TransferLineRequest(int ProductId, decimal QuantityRequested);

/// <summary>Dispatch body: one entry per line (lines left out dispatch 0).</summary>
public sealed record TransferDispatchRequest(IReadOnlyList<TransferDispatchLine> Lines, byte[] RowVersion);

public sealed record TransferDispatchLine(int StockTransferItemId, decimal QuantityDispatched);

/// <summary>Receive body: one entry per dispatched line.</summary>
public sealed record TransferReceiveRequest(IReadOnlyList<TransferReceiveLine> Lines, byte[] RowVersion);

/// <summary>VarianceReason is required (≤ 500 chars) when QuantityReceived &lt; dispatched.</summary>
public sealed record TransferReceiveLine(int StockTransferItemId, decimal QuantityReceived, string? VarianceReason);

/// <summary>Product row for the transfer line picker.</summary>
public sealed record TransferProductOptionDto(
    int ProductId, string Sku, string Name, string UnitCode, bool AllowsDecimal, decimal OnHandAtSource, decimal AvailableAtSource);

/// <summary>A generated file (transfer note).</summary>
public sealed record TransferNoteFile(string FileName, string ContentType, byte[] Content);
