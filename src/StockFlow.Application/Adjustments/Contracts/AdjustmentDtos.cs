using StockFlow.Application.Common;
using StockFlow.Application.Lookups;
using StockFlow.Domain.Enums;

namespace StockFlow.Application.Adjustments.Contracts;

/// <summary>allowedActions names for adjustments (U1). Values equal <see cref="StockFlow.Domain.Workflows.DocumentActions"/>.</summary>
public static class AdjustmentActions
{
    public const string Edit = "edit";
    public const string Delete = "delete";
    public const string Submit = "submit";
    public const string Approve = "approve";
    public const string Reject = "reject";
    public const string Cancel = "cancel";
    public const string Reverse = "reverse";

    public static readonly IReadOnlyList<string> All = [Edit, Delete, Submit, Approve, Reject, Cancel, Reverse];
}

/// <summary>Work-queue tabs of S-23. URL/query value is the slug (<see cref="AdjustmentListTabs"/>).</summary>
public enum AdjustmentListTab
{
    // Every adjustment in scope.
    All = 0,
    // "To approve": Submitted, in scope, the user has Adjustments.Approve and is not the creator/submitter.
    AwaitingApproval = 1,
    // "Drafts (mine)": Draft created by the current user.
    MyDrafts = 2,
}

public static class AdjustmentListTabs
{
    public const string AllSlug = "all";
    public const string AwaitingApprovalSlug = "awaiting-approval";
    public const string MyDraftsSlug = "drafts";

    public static AdjustmentListTab FromSlug(string? slug) => slug?.ToLowerInvariant() switch
    {
        AwaitingApprovalSlug or "to-approve" => AdjustmentListTab.AwaitingApproval,
        MyDraftsSlug or "my-drafts" => AdjustmentListTab.MyDrafts,
        _ => AdjustmentListTab.All,
    };

    public static string? ToSlug(AdjustmentListTab tab) => tab switch
    {
        AdjustmentListTab.AwaitingApproval => AwaitingApprovalSlug,
        AdjustmentListTab.MyDrafts => MyDraftsSlug,
        _ => null,
    };
}

/// <summary>List filter (bind with [FromQuery]). Dates are business dates on the created date, inclusive.</summary>
public sealed record AdjustmentFilter
{
    public AdjustmentListTab Tab { get; init; }
    public int? WarehouseId { get; init; }
    public AdjustmentReason? Reason { get; init; }
    public AdjustmentStatus? Status { get; init; }
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
}

/// <summary>S-23 row.</summary>
public sealed record AdjustmentListItemDto(
    int StockAdjustmentId,
    string AdjustmentNumber,
    DateTime CreatedAt,
    int WarehouseId,
    string WarehouseName,
    AdjustmentReason Reason,
    int LineCount,
    // Net value of the change (Σ resulting change × unit cost), 2 decimals; posted value once posted.
    decimal ValueOfChange,
    AdjustmentStatus Status,
    string CreatedByName);

/// <summary>S-25 detail and the form's load model. Implements U1 (allowedActions) and carries rowVersion.</summary>
public sealed record AdjustmentDto : IHasAllowedActions
{
    public int StockAdjustmentId { get; init; }
    public string AdjustmentNumber { get; init; } = "";
    public WarehouseRefDto Warehouse { get; init; } = new(0, "", "");
    public AdjustmentReason Reason { get; init; }
    public string? Notes { get; init; }
    public AdjustmentStatus Status { get; init; }

    public DateTime CreatedAt { get; init; }
    public string CreatedByName { get; init; } = "";
    public DateTime? SubmittedAt { get; init; }
    public string? SubmittedByName { get; init; }
    public DateTime? ApprovedAt { get; init; }
    public string? ApprovedByName { get; init; }
    public DateTime? PostedAt { get; init; }
    /// <summary>Set while a rejected Draft has not been resubmitted (the UI shows a banner).</summary>
    public string? RejectedReason { get; init; }
    /// <summary>Who rejected and when: there is no column, the real service reads the latest reject audit entry.</summary>
    public string? RejectedByName { get; init; }
    public DateTime? RejectedAt { get; init; }
    public DateTime? CancelledAt { get; init; }
    public string? CancelledByName { get; init; }
    public DateTime? ReversedAt { get; init; }
    public string? ReversedByName { get; init; }
    public string? ReverseReason { get; init; }

    public IReadOnlyList<AdjustmentLineDto> Lines { get; init; } = [];

    /// <summary>Σ value of increase lines (positive), 2 decimals.</summary>
    public decimal IncreaseValue { get; init; }
    /// <summary>Σ value of decrease lines (negative or 0), 2 decimals.</summary>
    public decimal DecreaseValue { get; init; }
    /// <summary>IncreaseValue + DecreaseValue ("Net change in value", also the list's value of change).</summary>
    public decimal NetValue { get; init; }

    /// <summary>BR-ADJ-03 for the current lines (Draft/Submitted); false once posted.</summary>
    public bool RequiresApproval { get; init; }
    /// <summary>The sentence shown in the approval hint, e.g. "This adjustment needs approval because it decreases stock, …". Null when no hint applies.</summary>
    public string? ApprovalReason { get; init; }
    /// <summary>Submitted only: true when any line's current on hand differs from OnHandAtSubmit (BR-ADJ-02 warning for approvers).</summary>
    public bool OnHandHasMoved { get; init; }

    public IReadOnlyList<string> AllowedActions { get; init; } = [];
    public byte[] RowVersion { get; init; } = [];
}

/// <summary>One adjustment line (inventory.StockAdjustmentItem plus display data).</summary>
public sealed record AdjustmentLineDto
{
    public int StockAdjustmentItemId { get; init; }
    public int ProductId { get; init; }
    public string Sku { get; init; } = "";
    public string ProductName { get; init; } = "";
    public string UnitCode { get; init; } = "";
    public bool AllowsDecimal { get; init; }

    public AdjustmentLineMode Mode { get; init; }
    /// <summary>Counted mode: counted quantity (≥ 0).</summary>
    public decimal? CountedQuantity { get; init; }
    /// <summary>Change mode: signed change (≠ 0).</summary>
    public decimal? QuantityChange { get; init; }
    /// <summary>On hand captured at submit (null while Draft).</summary>
    public decimal? OnHandAtSubmit { get; init; }
    /// <summary>On hand at the warehouse now (null when the user lacks Inventory.View). Drives the "on hand has moved" warning.</summary>
    public decimal? CurrentOnHand { get; init; }
    /// <summary>True when Submitted and CurrentOnHand ≠ OnHandAtSubmit.</summary>
    public bool OnHandMoved { get; init; }
    /// <summary>Change written at posting (Posted/Reversed only).</summary>
    public decimal? PostedQuantityChange { get; init; }
    /// <summary>The change this line makes: PostedQuantityChange once posted, else counted − on hand (at submit, else now) or the entered change.</summary>
    public decimal ResultingChange { get; init; }

    /// <summary>Product's current average cost at this warehouse; null when it has none yet (never received).</summary>
    public decimal? AverageCost { get; init; }
    /// <summary>Entered unit cost (required when <see cref="UnitCostRequired"/>), or the cost used at posting.</summary>
    public decimal? UnitCost { get; init; }
    /// <summary>True when the product has no average cost yet or the reason is Opening Stock (BR-ADJ-05/06).</summary>
    public bool UnitCostRequired { get; init; }
    /// <summary>ResultingChange × (UnitCost ?? AverageCost), rounded to 2 decimals (half away from zero).</summary>
    public decimal Value { get; init; }
}

/// <summary>Create/update body. One record for both; RowVersion required on update.</summary>
public sealed record AdjustmentSaveRequest
{
    public int WarehouseId { get; init; }
    public AdjustmentReason Reason { get; init; }
    /// <summary>Up to 1000 characters; required when Reason = Other (BR-ADJ-01).</summary>
    public string? Notes { get; init; }
    public IReadOnlyList<AdjustmentLineRequest> Lines { get; init; } = [];
    public byte[]? RowVersion { get; init; }
}

/// <summary>A line of <see cref="AdjustmentSaveRequest"/>. One line per product.</summary>
public sealed record AdjustmentLineRequest
{
    public int ProductId { get; init; }
    public AdjustmentLineMode Mode { get; init; }
    public decimal? CountedQuantity { get; init; }
    public decimal? QuantityChange { get; init; }
    /// <summary>Required (≥ 0, 4 decimals) when the product has no average cost or for Opening Stock; ignored otherwise.</summary>
    public decimal? UnitCost { get; init; }
}

/// <summary>Data the form needs before lines exist.</summary>
public sealed record AdjustmentFormOptionsDto(
    // Reason codes the current user may choose, in display order.
    IReadOnlyList<AdjustmentReason> Reasons,
    // Settings.AdjustmentApprovalThreshold (increase value above it needs approval).
    decimal ApprovalThreshold,
    string CurrencyCode);

/// <summary>Product row for the adjustment line picker.</summary>
public sealed record AdjustmentProductOptionDto(
    int ProductId,
    string Sku,
    string Name,
    string UnitCode,
    bool AllowsDecimal,
    decimal OnHand,
    decimal Available,
    // Null when the product has no average cost yet (unit cost must be entered).
    decimal? AverageCost,
    // True when the product already has transactions at this warehouse (Opening Stock is not allowed then, BR-ADJ-06).
    bool HasTransactions);

/// <summary>Result of <see cref="IStockAdjustmentService.PreviewAsync"/>.</summary>
public sealed record AdjustmentPreviewDto
{
    public IReadOnlyList<AdjustmentPreviewLineDto> Lines { get; init; } = [];
    public decimal IncreaseValue { get; init; }
    public decimal DecreaseValue { get; init; }
    public decimal NetValue { get; init; }
    public bool RequiresApproval { get; init; }
    /// <summary>Hint sentence: why approval is needed, or that submitting posts immediately.</summary>
    public string ApprovalHint { get; init; } = "";
}

public sealed record AdjustmentPreviewLineDto(
    int ProductId,
    decimal CurrentOnHand,
    // Null when the line is incomplete.
    decimal? ResultingChange,
    decimal? AverageCost,
    bool UnitCostRequired,
    // Null when the line is incomplete or has no cost yet.
    decimal? Value);
