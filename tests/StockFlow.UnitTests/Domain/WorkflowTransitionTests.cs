using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Inventory;
using StockFlow.Domain.Purchasing;
using StockFlow.Domain.Sales;

namespace StockFlow.UnitTests.Domain;

/// <summary>
/// Every (status × action) pair of every state machine in 02-workflows.md: allowed transitions reach the expected
/// status; every other pair throws invalid_transition and leaves the status unchanged. The expected tables are
/// written here independently of the production Workflow tables.
/// </summary>
public class WorkflowTransitionTests
{
    private static readonly Guid Creator = Guid.NewGuid();
    private static readonly Guid Other = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc);
    private const string Reason = "Because";

    private static void AssertRejected<TStatus>(Action act, Func<TStatus> status) where TStatus : struct, Enum
    {
        var before = status();
        var ex = Assert.Throws<DomainException>(act);
        Assert.Equal(ErrorCodes.InvalidTransition, ex.Code);
        Assert.Equal(before, status());
    }

    // ------------------------------------------------------------------ Purchase order
    private static PurchaseOrder Po(PurchaseOrderStatus status, decimal received = 0)
    {
        var po = new PurchaseOrder { CreatedBy = Creator };
        po.Items.Add(new PurchaseOrderItem { QuantityOrdered = 10, QuantityReceived = received, UnitPrice = 100 });
        po.ForceStatus(status);
        return po;
    }

    private static readonly Dictionary<string, (Action<PurchaseOrder> Act, PurchaseOrderStatus[] From, PurchaseOrderStatus? To)> PoActions = new()
    {
        ["submit"] = (p => p.Submit(Creator, Now, approvalThreshold: 0), [PurchaseOrderStatus.Draft], PurchaseOrderStatus.Submitted),
        ["approve"] = (p => p.Approve(Other, Now), [PurchaseOrderStatus.Submitted], PurchaseOrderStatus.Approved),
        ["reject"] = (p => p.Reject(Other, Now, Reason), [PurchaseOrderStatus.Submitted], PurchaseOrderStatus.Draft),
        ["cancel"] = (p => p.Cancel(Other, Now, Reason), [PurchaseOrderStatus.Draft, PurchaseOrderStatus.Submitted, PurchaseOrderStatus.Approved], PurchaseOrderStatus.Cancelled),
        ["close"] = (p => p.Close(Other, Now, Reason), [PurchaseOrderStatus.PartiallyReceived], PurchaseOrderStatus.Closed),
        ["edit"] = (p => p.EnsureEditable(), [PurchaseOrderStatus.Draft], null),
        ["receive"] = (p => p.EnsureCanReceive(), [PurchaseOrderStatus.Approved, PurchaseOrderStatus.PartiallyReceived], null),
        ["reverseReceipt"] = (p => p.EnsureCanReverseReceipt(), [PurchaseOrderStatus.PartiallyReceived, PurchaseOrderStatus.FullyReceived], null),
    };

    public static TheoryData<string, PurchaseOrderStatus> PoCases() => Cases<PurchaseOrderStatus>(PoActions.Keys);

    [Theory, MemberData(nameof(PoCases))]
    public void Purchase_order_transition(string action, PurchaseOrderStatus from)
    {
        var (act, allowedFrom, to) = PoActions[action];
        // Partially received documents carry a received quantity (needed for consistency, not for the rule).
        var po = Po(from, from is PurchaseOrderStatus.PartiallyReceived ? 4 : 0);
        if (allowedFrom.Contains(from))
        {
            act(po);
            Assert.Equal(to ?? from, po.Status);
        }
        else AssertRejected(() => act(po), () => po.Status);
    }

    [Fact]
    public void Purchase_order_submit_at_or_below_threshold_is_auto_approved()
    {
        var po = Po(PurchaseOrderStatus.Draft);
        po.Submit(Creator, Now, approvalThreshold: 1000m); // grand total exactly 1000
        Assert.Equal(PurchaseOrderStatus.Approved, po.Status);
        Assert.True(po.IsAutoApproved);
    }

    [Fact]
    public void Purchase_order_cannot_be_approved_or_rejected_by_creator_or_submitter()
    {
        var po = Po(PurchaseOrderStatus.Draft);
        po.Submit(Other, Now, 0);
        Assert.Equal(ErrorCodes.SelfApproval, Assert.Throws<DomainException>(() => po.Approve(Creator, Now)).Code);
        Assert.Equal(ErrorCodes.SelfApproval, Assert.Throws<DomainException>(() => po.Approve(Other, Now)).Code);
        Assert.Equal(ErrorCodes.SelfApproval, Assert.Throws<DomainException>(() => po.Reject(Other, Now, Reason)).Code);
        Assert.Equal(PurchaseOrderStatus.Submitted, po.Status);
    }

    [Fact]
    public void Purchase_order_with_receipts_cannot_be_cancelled()
    {
        var po = Po(PurchaseOrderStatus.Approved, received: 1);
        AssertRejected(() => po.Cancel(Other, Now, Reason), () => po.Status);
    }

    [Fact]
    public void Purchase_order_reason_is_required_for_reject_cancel_close()
    {
        Assert.Equal(ErrorCodes.ValidationFailed, Assert.Throws<DomainException>(() => Po(PurchaseOrderStatus.Submitted).Reject(Other, Now, " ")).Code);
        Assert.Equal(ErrorCodes.ValidationFailed, Assert.Throws<DomainException>(() => Po(PurchaseOrderStatus.Draft).Cancel(Other, Now, null)).Code);
        Assert.Equal(ErrorCodes.ValidationFailed, Assert.Throws<DomainException>(() => Po(PurchaseOrderStatus.PartiallyReceived, 2).Close(Other, Now, "")).Code);
    }

    [Theory]
    [InlineData(0, PurchaseOrderStatus.Approved)]
    [InlineData(4, PurchaseOrderStatus.PartiallyReceived)]
    [InlineData(10, PurchaseOrderStatus.FullyReceived)]
    public void Purchase_order_receipt_status_follows_received_quantities(decimal received, PurchaseOrderStatus expected)
    {
        foreach (var start in new[] { PurchaseOrderStatus.Approved, PurchaseOrderStatus.PartiallyReceived, PurchaseOrderStatus.FullyReceived })
        {
            var po = Po(start, received);
            po.RecalculateReceiptStatus();
            Assert.Equal(expected, po.Status);
        }
        foreach (var start in new[] { PurchaseOrderStatus.Draft, PurchaseOrderStatus.Submitted, PurchaseOrderStatus.Closed, PurchaseOrderStatus.Cancelled })
        {
            var po = Po(start, received);
            AssertRejected(() => po.RecalculateReceiptStatus(), () => po.Status);
        }
    }

    // ------------------------------------------------------------------ Sales order
    private static SalesOrder So(SalesOrderStatus status, decimal dispatched = 0)
    {
        var so = new SalesOrder { CreatedBy = Creator };
        so.Items.Add(new SalesOrderItem { QuantityOrdered = 8, QuantityDispatched = dispatched, UnitPrice = 10 });
        so.ForceStatus(status);
        return so;
    }

    private static readonly Dictionary<string, (Action<SalesOrder> Act, SalesOrderStatus[] From, SalesOrderStatus? To)> SoActions = new()
    {
        ["confirm"] = (s => s.Confirm(Creator, Now), [SalesOrderStatus.Draft], SalesOrderStatus.Confirmed),
        ["cancel"] = (s => s.Cancel(Creator, Now, Reason), [SalesOrderStatus.Draft, SalesOrderStatus.Confirmed], SalesOrderStatus.Cancelled),
        ["close"] = (s => s.Close(Creator, Now, Reason), [SalesOrderStatus.PartiallyDispatched], SalesOrderStatus.Closed),
        ["edit"] = (s => s.EnsureEditable(), [SalesOrderStatus.Draft], null),
        ["dispatch"] = (s => s.EnsureCanDispatch(), [SalesOrderStatus.Confirmed, SalesOrderStatus.PartiallyDispatched], null),
        ["reverseDispatch"] = (s => s.EnsureCanReverseDispatch(), [SalesOrderStatus.PartiallyDispatched, SalesOrderStatus.FullyDispatched], null),
    };

    public static TheoryData<string, SalesOrderStatus> SoCases() => Cases<SalesOrderStatus>(SoActions.Keys);

    [Theory, MemberData(nameof(SoCases))]
    public void Sales_order_transition(string action, SalesOrderStatus from)
    {
        var (act, allowedFrom, to) = SoActions[action];
        var so = So(from);
        if (allowedFrom.Contains(from))
        {
            act(so);
            Assert.Equal(to ?? from, so.Status);
        }
        else AssertRejected(() => act(so), () => so.Status);
    }

    [Fact]
    public void Sales_order_with_dispatches_cannot_be_cancelled()
    {
        var so = So(SalesOrderStatus.Confirmed, dispatched: 1);
        AssertRejected(() => so.Cancel(Creator, Now, Reason), () => so.Status);
    }

    [Theory]
    [InlineData(0, SalesOrderStatus.Confirmed)]
    [InlineData(5, SalesOrderStatus.PartiallyDispatched)]
    [InlineData(8, SalesOrderStatus.FullyDispatched)]
    public void Sales_order_dispatch_status_follows_dispatched_quantities(decimal dispatched, SalesOrderStatus expected)
    {
        var so = So(SalesOrderStatus.Confirmed, dispatched);
        so.RecalculateDispatchStatus();
        Assert.Equal(expected, so.Status);
        var closed = So(SalesOrderStatus.Closed, dispatched);
        AssertRejected(() => closed.RecalculateDispatchStatus(), () => closed.Status);
    }

    // ------------------------------------------------------------------ Transfer
    private static StockTransfer Trf(TransferStatus status, decimal dispatched = 10, decimal received = 10)
    {
        var t = new StockTransfer { CreatedBy = Creator, SourceWarehouseId = 1, DestinationWarehouseId = 2 };
        t.Items.Add(new StockTransferItem { QuantityRequested = 10, QuantityDispatched = dispatched, QuantityReceived = received });
        t.ForceStatus(status);
        return t;
    }

    private static readonly Dictionary<string, (Action<StockTransfer> Act, TransferStatus[] From, TransferStatus? To)> TrfActions = new()
    {
        ["submit"] = (t => t.Submit(Creator, Now), [TransferStatus.Draft], TransferStatus.Submitted),
        ["approve"] = (t => t.Approve(Other, Now), [TransferStatus.Submitted], TransferStatus.Approved),
        ["reject"] = (t => t.Reject(Other, Now, Reason), [TransferStatus.Submitted], TransferStatus.Draft),
        ["dispatch"] = (t => t.MarkDispatched(Other, Now), [TransferStatus.Approved], TransferStatus.InTransit),
        ["receive"] = (t => t.MarkReceived(Other, Now), [TransferStatus.InTransit], TransferStatus.Received),
        ["acknowledgeVariance"] = (t => t.AcknowledgeVariance(Creator, Now), [TransferStatus.VarianceReview], TransferStatus.Received),
        ["cancel"] = (t => t.Cancel(Creator, Now, Reason), [TransferStatus.Draft, TransferStatus.Submitted, TransferStatus.Approved], TransferStatus.Cancelled),
        ["edit"] = (t => t.EnsureEditable(), [TransferStatus.Draft], null),
    };

    public static TheoryData<string, TransferStatus> TrfCases() => Cases<TransferStatus>(TrfActions.Keys);

    [Theory, MemberData(nameof(TrfCases))]
    public void Transfer_transition(string action, TransferStatus from)
    {
        var (act, allowedFrom, to) = TrfActions[action];
        var t = Trf(from);
        if (allowedFrom.Contains(from))
        {
            act(t);
            Assert.Equal(to ?? from, t.Status);
        }
        else AssertRejected(() => act(t), () => t.Status);
    }

    [Fact]
    public void AT08_short_receipt_goes_to_variance_review_and_receiver_cannot_acknowledge()
    {
        var t = Trf(TransferStatus.InTransit, dispatched: 10, received: 8);
        t.MarkReceived(Other, Now);
        Assert.Equal(TransferStatus.VarianceReview, t.Status);
        Assert.Equal(2, t.Items[0].Variance);

        Assert.Equal(ErrorCodes.SelfApproval, Assert.Throws<DomainException>(() => t.AcknowledgeVariance(Other, Now)).Code);
        t.AcknowledgeVariance(Creator, Now);
        Assert.Equal(TransferStatus.Received, t.Status);
    }

    [Fact]
    public void Transfer_requester_cannot_approve_and_warehouses_must_differ()
    {
        var t = Trf(TransferStatus.Submitted);
        Assert.Equal(ErrorCodes.SelfApproval, Assert.Throws<DomainException>(() => t.Approve(Creator, Now)).Code);

        var same = new StockTransfer { SourceWarehouseId = 1, DestinationWarehouseId = 1 };
        Assert.Equal(ErrorCodes.ValidationFailed, Assert.Throws<DomainException>(() => same.Submit(Creator, Now)).Code);
    }

    // ------------------------------------------------------------------ Adjustment
    private static StockAdjustment Adj(AdjustmentStatus status)
    {
        var a = new StockAdjustment { CreatedBy = Creator };
        a.ForceStatus(status);
        return a;
    }

    private static readonly Dictionary<string, (Action<StockAdjustment> Act, AdjustmentStatus[] From, AdjustmentStatus? To)> AdjActions = new()
    {
        ["submit"] = (a => a.Submit(Creator, Now, requiresApproval: true), [AdjustmentStatus.Draft], AdjustmentStatus.Submitted),
        ["approve"] = (a => a.Approve(Other, Now), [AdjustmentStatus.Submitted], AdjustmentStatus.Posted),
        ["reject"] = (a => a.Reject(Other, Now, Reason), [AdjustmentStatus.Submitted], AdjustmentStatus.Draft),
        ["reverse"] = (a => a.Reverse(Other, Now, Reason), [AdjustmentStatus.Posted], AdjustmentStatus.Reversed),
        ["cancel"] = (a => a.Cancel(Creator, Now), [AdjustmentStatus.Draft, AdjustmentStatus.Submitted], AdjustmentStatus.Cancelled),
        ["edit"] = (a => a.EnsureEditable(), [AdjustmentStatus.Draft], null),
    };

    public static TheoryData<string, AdjustmentStatus> AdjCases() => Cases<AdjustmentStatus>(AdjActions.Keys);

    [Theory, MemberData(nameof(AdjCases))]
    public void Adjustment_transition(string action, AdjustmentStatus from)
    {
        var (act, allowedFrom, to) = AdjActions[action];
        var a = Adj(from);
        if (allowedFrom.Contains(from))
        {
            act(a);
            Assert.Equal(to ?? from, a.Status);
        }
        else AssertRejected(() => act(a), () => a.Status);
    }

    [Fact]
    public void Adjustment_below_threshold_posts_on_submit_and_creator_cannot_approve()
    {
        var a = Adj(AdjustmentStatus.Draft);
        a.Submit(Creator, Now, requiresApproval: false);
        Assert.Equal(AdjustmentStatus.Posted, a.Status);

        var b = Adj(AdjustmentStatus.Submitted);
        Assert.Equal(ErrorCodes.SelfApproval, Assert.Throws<DomainException>(() => b.Approve(Creator, Now)).Code);
    }

    // ------------------------------------------------------------------ Goods receipt / dispatch
    public static TheoryData<string, PostedDocumentStatus> PostedCases() => Cases<PostedDocumentStatus>(["post", "reverse", "edit"]);

    private static readonly Dictionary<string, (PostedDocumentStatus[] From, PostedDocumentStatus? To)> PostedTable = new()
    {
        ["post"] = ([PostedDocumentStatus.Draft], PostedDocumentStatus.Posted),
        ["reverse"] = ([PostedDocumentStatus.Posted], PostedDocumentStatus.Reversed),
        ["edit"] = ([PostedDocumentStatus.Draft], null),
    };

    [Theory, MemberData(nameof(PostedCases))]
    public void Goods_receipt_transition(string action, PostedDocumentStatus from)
    {
        var grn = new GoodsReceipt();
        grn.ForceStatus(from);
        Action act = action switch
        {
            "post" => () => grn.MarkPosted(Other, Now),
            "reverse" => () => grn.MarkReversed(Other, Now, Reason),
            _ => grn.EnsureEditable,
        };
        CheckPosted(action, from, act, () => grn.Status);
    }

    [Theory, MemberData(nameof(PostedCases))]
    public void Sales_dispatch_transition(string action, PostedDocumentStatus from)
    {
        var dsp = new SalesDispatch();
        dsp.ForceStatus(from);
        Action act = action switch
        {
            "post" => () => dsp.MarkPosted(Other, Now),
            "reverse" => () => dsp.MarkReversed(Other, Now, Reason),
            _ => dsp.EnsureEditable,
        };
        CheckPosted(action, from, act, () => dsp.Status);
    }

    private static void CheckPosted(string action, PostedDocumentStatus from, Action act, Func<PostedDocumentStatus> status)
    {
        var (allowedFrom, to) = PostedTable[action];
        if (allowedFrom.Contains(from))
        {
            act();
            Assert.Equal(to ?? from, status());
        }
        else AssertRejected(act, status);
    }

    private static TheoryData<string, TStatus> Cases<TStatus>(IEnumerable<string> actions) where TStatus : struct, Enum
    {
        var data = new TheoryData<string, TStatus>();
        foreach (var action in actions)
        foreach (var status in Enum.GetValues<TStatus>())
            data.Add(action, status);
        return data;
    }
}
