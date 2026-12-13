using StockFlow.Application.Adjustments.Contracts;
using StockFlow.Application.Common;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Web.Mocks.StockDocs;
using static StockFlow.UnitTests.StockDocs.MockStockDocsFixture;
using P = StockFlow.Web.Mocks.StockDocs.MockStockDocsSampleData;

namespace StockFlow.UnitTests.StockDocs;

/// <summary>The in-memory adjustment service behaves like BR-ADJ-01..07 / 02-workflows, so the screens can be reviewed on it.</summary>
public class MockStockAdjustmentServiceTests
{
    private readonly MockStockDocsStore _store = NewStore();

    private static AdjustmentSaveRequest Request(int warehouse, AdjustmentReason reason, params AdjustmentLineRequest[] lines) =>
        new() { WarehouseId = warehouse, Reason = reason, Notes = reason == AdjustmentReason.Other ? "Note" : null, Lines = lines };

    private static AdjustmentLineRequest Change(int product, decimal change, decimal? unitCost = null) =>
        new() { ProductId = product, Mode = AdjustmentLineMode.Change, QuantityChange = change, UnitCost = unitCost };

    [Fact]
    public async Task Sample_data_covers_every_status()
    {
        var page = await Adjustments(_store, Priya).ListAsync(new AdjustmentFilter(), new PageRequest(1, 100));
        Assert.True(page.TotalCount >= 10);
        Assert.All(Enum.GetValues<AdjustmentStatus>(), s => Assert.Contains(page.Items, i => i.Status == s));
    }

    [Fact]
    public async Task Decrease_needs_approval_and_approver_posts_it()
    {
        var tom = Adjustments(_store, Tom);
        var draft = await tom.CreateAsync(Request(Main, AdjustmentReason.Damaged, Change(P.HiVisVest, -4)));
        Assert.Equal(AdjustmentStatus.Draft, draft.Status);
        Assert.True(draft.RequiresApproval);
        Assert.Contains("needs approval because it decreases stock", draft.ApprovalReason);
        Assert.Contains(AdjustmentActions.Submit, draft.AllowedActions);
        Assert.Contains(AdjustmentActions.Delete, draft.AllowedActions);

        var submitted = await tom.SubmitAsync(draft.StockAdjustmentId, draft.RowVersion, Guid.NewGuid());
        Assert.Equal(AdjustmentStatus.Submitted, submitted.Status);
        Assert.Equal(64, submitted.Lines[0].OnHandAtSubmit);
        Assert.DoesNotContain(AdjustmentActions.Approve, submitted.AllowedActions);
        ThrowsCode(ErrorCodes.Forbidden, () => tom.ApproveAsync(draft.StockAdjustmentId, submitted.RowVersion, Guid.NewGuid()));

        var priya = Adjustments(_store, Priya);
        var forPriya = await priya.GetAsync(draft.StockAdjustmentId);
        Assert.Contains(AdjustmentActions.Approve, forPriya.AllowedActions);
        Assert.Contains(AdjustmentActions.Reject, forPriya.AllowedActions);
        var posted = await priya.ApproveAsync(draft.StockAdjustmentId, forPriya.RowVersion, Guid.NewGuid());
        Assert.Equal(AdjustmentStatus.Posted, posted.Status);
        Assert.Equal("Priya Nair", posted.ApprovedByName);
        Assert.Equal(-4, posted.Lines[0].PostedQuantityChange);
        Assert.Equal(60, _store.OnHand("MAIN", P.HiVisVest));
        Assert.Equal(new[] { AdjustmentActions.Reverse }, posted.AllowedActions);

        ThrowsCode(ErrorCodes.InvalidTransition, () => priya.ApproveAsync(draft.StockAdjustmentId, posted.RowVersion, Guid.NewGuid()));
    }

    [Fact]
    public async Task Small_increase_posts_on_submit_and_large_increase_needs_approval()
    {
        var tom = Adjustments(_store, Tom);
        var small = await tom.CreateAsync(Request(Main, AdjustmentReason.Found, Change(P.Lubricant, 10)));
        Assert.False(small.RequiresApproval);
        var posted = await tom.SubmitAsync(small.StockAdjustmentId, small.RowVersion, Guid.NewGuid());
        Assert.Equal(AdjustmentStatus.Posted, posted.Status);
        Assert.Equal(100, _store.OnHand("MAIN", P.Lubricant));

        var large = await tom.CreateAsync(Request(Main, AdjustmentReason.Found, Change(P.PalletWrap, 100)));
        Assert.True(large.RequiresApproval);
        Assert.Contains("above the approval threshold", large.ApprovalReason);
        var submitted = await tom.SubmitAsync(large.StockAdjustmentId, large.RowVersion, Guid.NewGuid());
        Assert.Equal(AdjustmentStatus.Submitted, submitted.Status);
    }

    [Fact]
    public async Task Preview_computes_counted_change_values_and_hint_on_the_server()
    {
        var preview = await Adjustments(_store, Priya).PreviewAsync(new AdjustmentSaveRequest
        {
            WarehouseId = South, Reason = AdjustmentReason.CountCorrection,
            Lines =
            [
                new() { ProductId = P.HexNutM8, Mode = AdjustmentLineMode.Counted, CountedQuantity = 2100 },
                new() { ProductId = P.HiVisVest, Mode = AdjustmentLineMode.Counted, CountedQuantity = 24 },
            ],
        });
        Assert.Equal(-40, preview.Lines[0].ResultingChange);
        Assert.Equal(-6.00m, preview.Lines[0].Value);
        Assert.Equal(2, preview.Lines[1].ResultingChange);
        Assert.Equal(13.50m, preview.IncreaseValue);
        Assert.Equal(-6.00m, preview.DecreaseValue);
        Assert.Equal(7.50m, preview.NetValue);
        Assert.True(preview.RequiresApproval);
    }

    [Fact]
    public async Task Approver_cannot_approve_own_adjustment()
    {
        var priya = Adjustments(_store, Priya);
        var own = await priya.GetAsync(97);
        Assert.DoesNotContain(AdjustmentActions.Approve, own.AllowedActions);
        ThrowsCode(ErrorCodes.SelfApproval, () => priya.ApproveAsync(97, own.RowVersion, Guid.NewGuid()));
        ThrowsCode(ErrorCodes.SelfApproval, () => priya.RejectAsync(97, "No", own.RowVersion));

        var queue = await priya.ListAsync(new AdjustmentFilter { Tab = AdjustmentListTab.AwaitingApproval }, new PageRequest());
        Assert.DoesNotContain(queue.Items, i => i.StockAdjustmentId == 97);
        Assert.Contains(queue.Items, i => i.StockAdjustmentId == 95);
    }

    [Fact]
    public async Task On_hand_moved_since_submit_is_flagged()
    {
        var doc = await Adjustments(_store, Priya).GetAsync(95);
        Assert.True(doc.OnHandHasMoved);
        var bolt = doc.Lines.Single(l => l.ProductId == P.BoltM8);
        Assert.True(bolt.OnHandMoved);
        Assert.Equal(4800, bolt.OnHandAtSubmit);
        Assert.Equal(4760, bolt.CurrentOnHand);
        Assert.False(doc.Lines.Single(l => l.ProductId == P.HexNutM8).OnHandMoved);
    }

    [Fact]
    public async Task Decrease_beyond_available_fails_at_posting_with_insufficient_stock()
    {
        var tom = Adjustments(_store, Tom);
        var draft = await tom.CreateAsync(Request(Main, AdjustmentReason.LostOrStolen, Change(P.HiVisVest, -50)));
        var submitted = await tom.SubmitAsync(draft.StockAdjustmentId, draft.RowVersion, Guid.NewGuid());
        _store.Balance("MAIN", P.HiVisVest).OnHand = 20; // stock moved after submit (BR-ADJ-07)
        var ex = Assert.ThrowsAny<DomainException>(() =>
            Adjustments(_store, Priya).ApproveAsync(draft.StockAdjustmentId, submitted.RowVersion, Guid.NewGuid()).GetAwaiter().GetResult());
        Assert.Equal(ErrorCodes.InsufficientStock, ex.Code);
        var line = Assert.Single((IReadOnlyList<InsufficientStockLine>)ex.Details!);
        Assert.Equal("SKU-4410", line.Sku);
        Assert.Equal(20, line.Available);
    }

    [Fact]
    public async Task Stale_row_version_is_a_version_conflict()
    {
        var tom = Adjustments(_store, Tom);
        var doc = await tom.GetAsync(100);
        var updated = await tom.UpdateAsync(100, Request(Main, AdjustmentReason.Found, Change(P.CableTies, 60, 0.80m)) with { RowVersion = doc.RowVersion });
        Assert.NotEqual(doc.RowVersion, updated.RowVersion);
        ThrowsCode(ErrorCodes.VersionConflict, () => tom.SubmitAsync(100, doc.RowVersion, Guid.NewGuid()));
    }

    [Fact]
    public async Task Idempotency_key_replays_and_rejects_a_different_body()
    {
        var tom = Adjustments(_store, Tom);
        var draft = await tom.CreateAsync(Request(Main, AdjustmentReason.Found, Change(P.Lubricant, 5)));
        var key = Guid.NewGuid();
        var first = await tom.SubmitAsync(draft.StockAdjustmentId, draft.RowVersion, key);
        var replay = await tom.SubmitAsync(draft.StockAdjustmentId, draft.RowVersion, key);
        Assert.Same(first, replay);
        Assert.Equal(95, _store.OnHand("MAIN", P.Lubricant)); // posted once

        var other = await tom.CreateAsync(Request(Main, AdjustmentReason.Found, Change(P.Lubricant, 5)));
        ThrowsCode(ErrorCodes.IdempotencyMismatch, () => tom.SubmitAsync(other.StockAdjustmentId, other.RowVersion, key));
    }

    [Fact]
    public async Task Reverse_restores_stock_and_needs_reversals_permission()
    {
        ThrowsCode(ErrorCodes.Forbidden, () => Adjustments(_store, Tom).ReverseAsync(92, "Wrong", [], Guid.NewGuid()));
        var priya = Adjustments(_store, Priya);
        var doc = await priya.GetAsync(92);
        var reversed = await priya.ReverseAsync(92, "Entered twice", doc.RowVersion, Guid.NewGuid());
        Assert.Equal(AdjustmentStatus.Reversed, reversed.Status);
        Assert.Equal("Entered twice", reversed.ReverseReason);
        Assert.Equal(70, _store.OnHand("MAIN", P.HiVisVest));
        Assert.Empty(reversed.AllowedActions);
    }

    [Fact]
    public async Task Reject_returns_to_draft_with_reason_and_cancel_ends_it()
    {
        var priya = Adjustments(_store, Priya);
        var doc = await priya.GetAsync(96);
        var rejected = await priya.RejectAsync(96, "Recount first", doc.RowVersion);
        Assert.Equal(AdjustmentStatus.Draft, rejected.Status);
        Assert.Equal("Recount first", rejected.RejectedReason);
        Assert.Equal("Priya Nair", rejected.RejectedByName);
        ThrowsCode(ErrorCodes.ValidationFailed, () => priya.RejectAsync(89, " ", priya.GetAsync(89).Result.RowVersion));

        var lena = Adjustments(_store, Lena);
        var cancelled = await lena.CancelAsync(96, null, rejected.RowVersion);
        Assert.Equal(AdjustmentStatus.Cancelled, cancelled.Status);
        ThrowsCode(ErrorCodes.InvalidTransition, () => lena.SubmitAsync(96, cancelled.RowVersion, Guid.NewGuid()));
    }

    [Fact]
    public async Task Warehouse_scope_limits_list_and_detail()
    {
        var tom = Adjustments(_store, Tom);
        var page = await tom.ListAsync(new AdjustmentFilter(), new PageRequest(1, 100));
        Assert.All(page.Items, i => Assert.Equal("Main Warehouse", i.WarehouseName));
        ThrowsCode(ErrorCodes.NotFound, () => tom.GetAsync(96));
        ThrowsCode(ErrorCodes.NotFound, () => tom.CreateAsync(Request(North, AdjustmentReason.Found, Change(P.Lubricant, 1))));
    }

    [Fact]
    public async Task Validation_and_opening_stock_rules()
    {
        var tom = Adjustments(_store, Tom);
        var ex = Assert.ThrowsAny<DomainException>(() => tom.CreateAsync(new AdjustmentSaveRequest
        {
            WarehouseId = Main, Reason = AdjustmentReason.Other,
            Lines = [Change(P.Lubricant, 0), Change(P.CableTies, 3)],
        }).GetAwaiter().GetResult());
        Assert.Equal(ErrorCodes.ValidationFailed, ex.Code);
        Assert.Contains(ex.Errors, e => e.Field == "notes");
        Assert.Contains(ex.Errors, e => e.Field == "lines[0].quantityChange");
        Assert.Contains(ex.Errors, e => e.Field == "lines[1].unitCost");

        var options = await tom.GetFormOptionsAsync();
        Assert.DoesNotContain(AdjustmentReason.OpeningStock, options.Reasons);
        ThrowsCode(ErrorCodes.Forbidden, () => tom.CreateAsync(Request(Main, AdjustmentReason.OpeningStock, Change(P.LabelRibbon, 10, 4m))));

        var priya = Adjustments(_store, Priya);
        Assert.Contains(AdjustmentReason.OpeningStock, (await priya.GetFormOptionsAsync()).Reasons);
        var opening = await priya.CreateAsync(Request(South, AdjustmentReason.OpeningStock, Change(P.LabelRibbon, 10, 4m)));
        Assert.False(opening.RequiresApproval);
        Assert.True(opening.Lines[0].UnitCostRequired);
        var posted = await priya.SubmitAsync(opening.StockAdjustmentId, opening.RowVersion, Guid.NewGuid());
        Assert.Equal(AdjustmentStatus.Posted, posted.Status);
        Assert.Equal(4m, _store.Product(P.LabelRibbon)!.AverageCost);

        var decrease = Assert.ThrowsAny<DomainException>(() => priya.CreateAsync(Request(North, AdjustmentReason.OpeningStock, Change(P.BoltM8, -1, 1m))).GetAwaiter().GetResult());
        Assert.Contains(decrease.Errors, e => e.Field == "lines[0].productId"); // has transactions already
        Assert.Contains(decrease.Errors, e => e.Field == "lines[0].quantityChange"); // increases only
    }

    [Fact]
    public async Task Only_the_creator_deletes_a_never_submitted_draft()
    {
        Assert.DoesNotContain(AdjustmentActions.Delete, (await Adjustments(_store, Tom).GetAsync(99)).AllowedActions); // submitted once
        var priyaView = await Adjustments(_store, Priya).GetAsync(100);
        Assert.DoesNotContain(AdjustmentActions.Delete, priyaView.AllowedActions);
        var tom = Adjustments(_store, Tom);
        await tom.DeleteAsync(100, (await tom.GetAsync(100)).RowVersion);
        ThrowsCode(ErrorCodes.NotFound, () => tom.GetAsync(100));
    }
}
