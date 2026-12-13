using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Adjustments;
using StockFlow.Application.Adjustments.Contracts;
using StockFlow.Application.Common;
using StockFlow.Application.Inventory.Posting;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Inventory;
using StockFlow.IntegrationTests.Infrastructure;
using static StockFlow.IntegrationTests.StockDocs.StockDocsKit;

namespace StockFlow.IntegrationTests.StockDocs;

/// <summary>Stock adjustments through the real service on SQL Server (BR-ADJ-01..07, AT-04, AT-07, reversal, scope, audit).</summary>
[Collection(StockDocsCollection.Name)]
public class StockAdjustmentServiceTests(StockFlowWebFactory factory)
{
    private readonly StockDocsKit _kit = new(factory);

    private Task<int> Main() => _kit.Data.WarehouseIdAsync("MAIN");
    private Task<int> North() => _kit.Data.WarehouseIdAsync("NORTH");

    // ------------------------------------------------------------------ BR-ADJ-06 opening stock

    [Fact]
    public async Task BR_ADJ_06_opening_stock_posts_without_approval_at_the_entered_cost_and_sets_the_average()
    {
        var main = await Main();
        var productId = await _kit.Data.CreateProductAsync();

        var result = await _kit.OpeningStockAsync(productId, main, 10, 4.5m);

        Assert.StartsWith("ADJ-", result.AdjustmentNumber);
        Assert.Equal(AdjustmentStatus.Posted, result.Status);
        Assert.False(result.RequiresApproval);
        Assert.Equal(10m, await _kit.OnHandAsync(productId, main));
        Assert.Equal(4.5m, (await _kit.Data.ProductAsync(productId)).AverageCost);
        var row = Assert.Single(await _kit.Data.LedgerAsync(productId));
        Assert.Equal(TransactionType.OpeningStock, row.TransactionType);
        Assert.Equal(4.5m, row.UnitCost);
        Assert.Equal(10m, result.Lines.Single().PostedQuantityChange);
        Assert.Equal(45m, result.NetValue);
    }

    [Fact]
    public async Task BR_ADJ_06_opening_stock_only_where_product_and_warehouse_have_no_earlier_transactions()
    {
        var main = await Main();
        var north = await North();
        var productId = await _kit.Data.CreateProductAsync();
        await _kit.OpeningStockAsync(productId, main, 5, 2m);

        var error = await ErrorOf(() => _kit.Adjustments(Users.Inventory, s => s.CreateAsync(Change(main, AdjustmentReason.OpeningStock, productId, 3, 2m))));
        Assert.Equal(ErrorCodes.ValidationFailed, error.Code);
        Assert.Contains(error.Errors!, e => e.Field == "lines[0].productId");

        // Another warehouse of the same product has no transactions yet: allowed.
        await _kit.OpeningStockAsync(productId, north, 5, 4m);
        Assert.Equal(3m, (await _kit.Data.ProductAsync(productId)).AverageCost);
    }

    [Fact]
    public async Task BR_ADJ_06_opening_stock_draft_is_rechecked_at_posting()
    {
        var main = await Main();
        var productId = await _kit.Data.CreateProductAsync();
        var draft = await _kit.Adjustments(Users.Inventory, s => s.CreateAsync(Change(main, AdjustmentReason.OpeningStock, productId, 3, 2m)));
        await _kit.OpeningStockAsync(productId, main, 1, 1m); // a transaction appears after the draft was saved

        var error = await ErrorOf(() => _kit.Adjustments(Users.Inventory, s => s.SubmitAsync(draft.StockAdjustmentId, draft.RowVersion, Guid.NewGuid())));
        Assert.Equal(ErrorCodes.ValidationFailed, error.Code);
        Assert.Equal(AdjustmentStatus.Draft, (await _kit.Adjustments(Users.Inventory, s => s.GetAsync(draft.StockAdjustmentId))).Status);
    }

    [Fact]
    public async Task BR_ADJ_06_opening_stock_needs_the_permission_increases_only_and_a_unit_cost()
    {
        var main = await Main();
        var productId = await _kit.Data.CreateProductAsync();

        Assert.Equal(ErrorCodes.Forbidden,
            await CodeOf(() => _kit.Adjustments(Users.Warehouse, s => s.CreateAsync(Change(main, AdjustmentReason.OpeningStock, productId, 3, 1m)))));
        var decrease = await ErrorOf(() => _kit.Adjustments(Users.Inventory, s => s.CreateAsync(Change(main, AdjustmentReason.OpeningStock, productId, -3, 1m))));
        Assert.Contains(decrease.Errors!, e => e.Field == "lines[0].quantityChange");
        var noCost = await ErrorOf(() => _kit.Adjustments(Users.Inventory, s => s.CreateAsync(Change(main, AdjustmentReason.OpeningStock, productId, 3))));
        Assert.Contains(noCost.Errors!, e => e.Field == "lines[0].unitCost");
        var options = await _kit.Adjustments(Users.Warehouse, s => s.GetFormOptionsAsync());
        Assert.DoesNotContain(AdjustmentReason.OpeningStock, options.Reasons);
        Assert.Contains(AdjustmentReason.OpeningStock, (await _kit.Adjustments(Users.Inventory, s => s.GetFormOptionsAsync())).Reasons);
    }

    // ------------------------------------------------------------------ BR-ADJ-01 header rules

    [Fact]
    public async Task BR_ADJ_01_reason_Other_needs_a_note_and_one_line_per_product()
    {
        var main = await Main();
        var productId = await _kit.Data.CreateProductAsync(averageCost: 1m);

        var other = await ErrorOf(() => _kit.Adjustments(Users.Warehouse, s => s.CreateAsync(Change(main, AdjustmentReason.Other, productId, 1))));
        Assert.Contains(other.Errors!, e => e.Field == "notes");
        var twice = await ErrorOf(() => _kit.Adjustments(Users.Warehouse, s => s.CreateAsync(new AdjustmentSaveRequest
        {
            WarehouseId = main, Reason = AdjustmentReason.Found,
            Lines =
            [
                new AdjustmentLineRequest { ProductId = productId, Mode = AdjustmentLineMode.Change, QuantityChange = 1 },
                new AdjustmentLineRequest { ProductId = productId, Mode = AdjustmentLineMode.Counted, CountedQuantity = 3 },
            ],
        })));
        Assert.Contains(twice.Errors!, e => e.Field == "lines[1].productId");
        var ok = await _kit.Adjustments(Users.Warehouse, s => s.CreateAsync(Change(main, AdjustmentReason.Other, productId, 1, notes: "Found behind the rack")));
        Assert.Equal(AdjustmentStatus.Draft, ok.Status);
    }

    [Fact]
    public async Task BR_ADJ_01_warehouse_out_of_scope_is_not_found()
    {
        var north = await North();
        var productId = await _kit.Data.CreateProductAsync(averageCost: 1m);

        Assert.Equal(ErrorCodes.NotFound,
            await CodeOf(() => _kit.Adjustments(Users.Warehouse, s => s.CreateAsync(Change(north, AdjustmentReason.Found, productId, 1)))));
        Assert.Equal(ErrorCodes.NotFound, await CodeOf(() => _kit.Adjustments(Users.Warehouse, s => s.SearchProductsAsync(north, null))));
    }

    [Fact]
    public async Task Scope_warehouse_manager_gets_404_for_an_adjustment_of_another_warehouse_and_does_not_list_it()
    {
        var north = await North();
        var productId = await _kit.Data.CreateProductAsync(averageCost: 1m);
        var draft = await _kit.Adjustments(Users.Warehouse2, s => s.CreateAsync(Change(north, AdjustmentReason.Found, productId, 1)));

        Assert.Equal(ErrorCodes.NotFound, await CodeOf(() => _kit.Adjustments(Users.Warehouse, s => s.GetAsync(draft.StockAdjustmentId))));
        Assert.Equal(ErrorCodes.NotFound,
            await CodeOf(() => _kit.Adjustments(Users.Warehouse, s => s.CancelAsync(draft.StockAdjustmentId, null, draft.RowVersion))));
        var list = await _kit.Adjustments(Users.Warehouse, s => s.ListAsync(new AdjustmentFilter(), new PageRequest(1, 100, search: draft.AdjustmentNumber)));
        Assert.Empty(list.Items);
        var inventory = await _kit.Adjustments(Users.Inventory, s => s.ListAsync(new AdjustmentFilter(), new PageRequest(1, 100, search: draft.AdjustmentNumber)));
        Assert.Single(inventory.Items);
    }

    // ------------------------------------------------------------------ BR-ADJ-03 approval rule

    [Fact]
    public async Task BR_ADJ_03_increase_value_equal_to_the_threshold_posts_and_above_it_needs_approval()
    {
        var main = await Main();
        var threshold = await _kit.ThresholdAsync();
        var productId = await _kit.Data.CreateProductAsync();
        await _kit.OpeningStockAsync(productId, main, 1, 10m); // average 10
        var atThreshold = threshold / 10m;

        var preview = await _kit.Adjustments(Users.Warehouse, s => s.PreviewAsync(Change(main, AdjustmentReason.Found, productId, atThreshold)));
        Assert.False(preview.RequiresApproval);
        Assert.Equal(threshold, preview.IncreaseValue);
        Assert.Equal(AdjustmentRules.NoApprovalHint, preview.ApprovalHint);
        var posted = await _kit.CreateAndSubmitAsync(Users.Warehouse, Change(main, AdjustmentReason.Found, productId, atThreshold));
        Assert.Equal(AdjustmentStatus.Posted, posted.Status);

        var above = await _kit.Adjustments(Users.Warehouse, s => s.PreviewAsync(Change(main, AdjustmentReason.Found, productId, atThreshold + 0.01m)));
        Assert.True(above.RequiresApproval);
        Assert.StartsWith("This adjustment needs approval because its increase value", above.ApprovalHint);
        var submitted = await _kit.CreateAndSubmitAsync(Users.Warehouse, Change(main, AdjustmentReason.Found, productId, atThreshold + 0.01m));
        Assert.Equal(AdjustmentStatus.Submitted, submitted.Status);
        Assert.Equal(1m + atThreshold, await _kit.OnHandAsync(productId, main)); // the second one changed no stock
    }

    [Fact]
    public async Task BR_ADJ_03_any_decrease_needs_approval_and_changes_no_stock_at_submit()
    {
        var main = await Main();
        var productId = await _kit.Data.CreateProductAsync();
        await _kit.OpeningStockAsync(productId, main, 10, 1m);

        var submitted = await _kit.CreateAndSubmitAsync(Users.Warehouse, Change(main, AdjustmentReason.Damaged, productId, -1));

        Assert.Equal(AdjustmentStatus.Submitted, submitted.Status);
        Assert.True(submitted.RequiresApproval);
        Assert.Equal(AdjustmentRules.DecreaseHint, submitted.ApprovalReason);
        Assert.Equal(10m, submitted.Lines.Single().OnHandAtSubmit);
        Assert.Equal(10m, await _kit.OnHandAsync(productId, main));
        Assert.Contains(AdjustmentActions.Approve, (await _kit.Adjustments(Users.Inventory, s => s.GetAsync(submitted.StockAdjustmentId))).AllowedActions);
        var queue = await _kit.Adjustments(Users.Inventory, s => s.ListAsync(new AdjustmentFilter { Tab = AdjustmentListTab.AwaitingApproval },
            new PageRequest(1, 100, search: submitted.AdjustmentNumber)));
        Assert.Single(queue.Items);
        Assert.Equal(-1m, queue.Items[0].ValueOfChange);
    }

    // ------------------------------------------------------------------ BR-ADJ-04 approval

    [Fact]
    public async Task BR_ADJ_04_creator_cannot_approve_own_adjustment_self_approval()
    {
        var main = await Main();
        var productId = await _kit.Data.CreateProductAsync();
        await _kit.OpeningStockAsync(productId, main, 10, 1m);
        var submitted = await _kit.CreateAndSubmitAsync(Users.Inventory, Change(main, AdjustmentReason.Damaged, productId, -2));

        Assert.DoesNotContain(AdjustmentActions.Approve, submitted.AllowedActions);
        Assert.Equal(ErrorCodes.SelfApproval,
            await CodeOf(() => _kit.Adjustments(Users.Inventory, s => s.ApproveAsync(submitted.StockAdjustmentId, submitted.RowVersion, Guid.NewGuid()))));
        Assert.Equal(ErrorCodes.SelfApproval,
            await CodeOf(() => _kit.Adjustments(Users.Inventory, s => s.RejectAsync(submitted.StockAdjustmentId, "no", submitted.RowVersion))));
        Assert.Equal(ErrorCodes.Forbidden,
            await CodeOf(() => _kit.Adjustments(Users.Warehouse, s => s.ApproveAsync(submitted.StockAdjustmentId, submitted.RowVersion, Guid.NewGuid()))));
        Assert.Equal(10m, await _kit.OnHandAsync(productId, main));
    }

    [Fact]
    public async Task BR_ADJ_04_approval_by_another_user_posts_the_decrease_at_average_cost()
    {
        var main = await Main();
        var productId = await _kit.Data.CreateProductAsync();
        await _kit.OpeningStockAsync(productId, main, 10, 2.5m);
        var submitted = await _kit.CreateAndSubmitAsync(Users.Warehouse, Change(main, AdjustmentReason.Damaged, productId, -4));

        var posted = await _kit.Adjustments(Users.Inventory, s => s.ApproveAsync(submitted.StockAdjustmentId, submitted.RowVersion, Guid.NewGuid()));

        Assert.Equal(AdjustmentStatus.Posted, posted.Status);
        Assert.NotNull(posted.ApprovedByName);
        Assert.Equal(6m, await _kit.OnHandAsync(productId, main));
        var row = (await _kit.Data.LedgerAsync(productId)).Last();
        Assert.Equal(TransactionType.AdjustmentDecrease, row.TransactionType);
        Assert.Equal(2.5m, row.UnitCost);
        Assert.Equal(-10m, posted.NetValue);
        Assert.Equal([AdjustmentActions.Reverse], posted.AllowedActions);
    }

    [Fact]
    public async Task Reject_returns_to_Draft_with_reason_and_rejecter_and_blocks_delete()
    {
        var main = await Main();
        var productId = await _kit.Data.CreateProductAsync();
        await _kit.OpeningStockAsync(productId, main, 10, 1m);
        var submitted = await _kit.CreateAndSubmitAsync(Users.Warehouse, Change(main, AdjustmentReason.Damaged, productId, -2));

        Assert.Equal(ErrorCodes.ValidationFailed,
            await CodeOf(() => _kit.Adjustments(Users.Inventory, s => s.RejectAsync(submitted.StockAdjustmentId, "  ", submitted.RowVersion))));
        var rejected = await _kit.Adjustments(Users.Inventory, s => s.RejectAsync(submitted.StockAdjustmentId, "Count again", submitted.RowVersion));

        Assert.Equal(AdjustmentStatus.Draft, rejected.Status);
        Assert.Equal("Count again", rejected.RejectedReason);
        Assert.False(string.IsNullOrEmpty(rejected.RejectedByName));
        Assert.NotNull(rejected.RejectedAt);
        Assert.Null(rejected.Lines.Single().OnHandAtSubmit);
        Assert.Contains(AdjustmentActions.Edit, (await _kit.Adjustments(Users.Warehouse, s => s.GetAsync(submitted.StockAdjustmentId))).AllowedActions);
        Assert.DoesNotContain(AdjustmentActions.Delete, (await _kit.Adjustments(Users.Warehouse, s => s.GetAsync(submitted.StockAdjustmentId))).AllowedActions);
        Assert.Equal(ErrorCodes.Forbidden,
            await CodeOf(() => _kit.Adjustments(Users.Warehouse, s => s.DeleteAsync(rejected.StockAdjustmentId, rejected.RowVersion))));
    }

    // ------------------------------------------------------------------ BR-ADJ-02 counted quantity

    [Fact]
    public async Task BR_ADJ_02_counted_change_is_computed_at_posting_after_stock_moved_and_the_approver_is_warned()
    {
        var main = await Main();
        var productId = await _kit.Data.CreateProductAsync();
        await _kit.OpeningStockAsync(productId, main, 10, 1m);
        var counted = await _kit.CreateAndSubmitAsync(Users.Warehouse, Counted(main, productId, 7));
        Assert.Equal(AdjustmentStatus.Submitted, counted.Status);
        Assert.Equal(-3m, counted.Lines.Single().ResultingChange);

        await _kit.CreateAndSubmitAsync(Users.Inventory, Change(main, AdjustmentReason.Found, productId, 5)); // on hand 15 now

        var approverView = await _kit.Adjustments(Users.Inventory, s => s.GetAsync(counted.StockAdjustmentId));
        Assert.True(approverView.OnHandHasMoved);
        Assert.True(approverView.Lines.Single().OnHandMoved);
        Assert.Equal(10m, approverView.Lines.Single().OnHandAtSubmit);
        Assert.Equal(15m, approverView.Lines.Single().CurrentOnHand);

        var posted = await _kit.Adjustments(Users.Inventory, s => s.ApproveAsync(approverView.StockAdjustmentId, approverView.RowVersion, Guid.NewGuid()));
        Assert.Equal(-8m, posted.Lines.Single().PostedQuantityChange); // 7 − 15, not 7 − 10
        Assert.Equal(7m, await _kit.OnHandAsync(productId, main));
    }

    // ------------------------------------------------------------------ BR-ADJ-05 first cost

    [Fact]
    public async Task BR_ADJ_05_increase_of_a_product_without_average_needs_a_unit_cost_which_sets_the_average()
    {
        var main = await Main();
        var productId = await _kit.Data.CreateProductAsync();

        var missing = await ErrorOf(() => _kit.Adjustments(Users.Warehouse, s => s.CreateAsync(Change(main, AdjustmentReason.Found, productId, 5))));
        Assert.Contains(missing.Errors!, e => e.Field == "lines[0].unitCost");
        var preview = await _kit.Adjustments(Users.Warehouse, s => s.PreviewAsync(Change(main, AdjustmentReason.Found, productId, 5, 3m)));
        Assert.True(preview.Lines.Single().UnitCostRequired);
        Assert.Null(preview.Lines.Single().AverageCost);

        var posted = await _kit.CreateAndSubmitAsync(Users.Warehouse, Change(main, AdjustmentReason.Found, productId, 5, 3m));

        Assert.Equal(AdjustmentStatus.Posted, posted.Status);
        Assert.Equal(3m, (await _kit.Data.ProductAsync(productId)).AverageCost);
        var row = Assert.Single(await _kit.Data.LedgerAsync(productId));
        Assert.Equal(TransactionType.AdjustmentIncrease, row.TransactionType);
        Assert.Equal(3m, row.UnitCost);
    }

    [Fact]
    public async Task BR_ADJ_05_increase_of_a_product_with_average_is_costed_at_the_average_ignoring_entered_cost()
    {
        var main = await Main();
        var productId = await _kit.Data.CreateProductAsync();
        await _kit.OpeningStockAsync(productId, main, 10, 2m);

        var posted = await _kit.CreateAndSubmitAsync(Users.Warehouse, Change(main, AdjustmentReason.Found, productId, 2, 99m));

        Assert.Equal(2m, (await _kit.Data.LedgerAsync(productId)).Last().UnitCost);
        Assert.Equal(2m, (await _kit.Data.ProductAsync(productId)).AverageCost);
        Assert.Equal(4m, posted.NetValue);
    }

    // ------------------------------------------------------------------ BR-ADJ-07 / AT-04

    [Fact]
    public async Task BR_ADJ_07_decrease_is_checked_again_at_posting_not_only_at_submit()
    {
        var main = await Main();
        var productId = await _kit.Data.CreateProductAsync();
        await _kit.OpeningStockAsync(productId, main, 5, 1m);
        var first = await _kit.CreateAndSubmitAsync(Users.Warehouse, Change(main, AdjustmentReason.Damaged, productId, -5));
        var second = await _kit.CreateAndSubmitAsync(Users.Warehouse, Change(main, AdjustmentReason.Damaged, productId, -5));

        await _kit.Adjustments(Users.Inventory, s => s.ApproveAsync(first.StockAdjustmentId, first.RowVersion, Guid.NewGuid()));
        var error = await ErrorOf(() => _kit.Adjustments(Users.Inventory, s => s.ApproveAsync(second.StockAdjustmentId, second.RowVersion, Guid.NewGuid())));

        Assert.Equal(ErrorCodes.InsufficientStock, error.Code);
        var line = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<InsufficientStockLine>>(error.Details));
        Assert.Equal(second.Lines.Single().StockAdjustmentItemId, line.LineId);
        Assert.Equal(AdjustmentStatus.Submitted, (await _kit.Adjustments(Users.Inventory, s => s.GetAsync(second.StockAdjustmentId))).Status);
        Assert.Equal(0m, await _kit.OnHandAsync(productId, main));
    }

    [Fact]
    public async Task AT_04_two_concurrent_decreases_of_5_with_5_available_exactly_one_succeeds()
    {
        var main = await Main();
        var productId = await _kit.Data.CreateProductAsync();
        await _kit.OpeningStockAsync(productId, main, 5, 1m);
        var docs = new[]
        {
            await _kit.CreateAndSubmitAsync(Users.Warehouse, Change(main, AdjustmentReason.Damaged, productId, -5)),
            await _kit.CreateAndSubmitAsync(Users.Warehouse, Change(main, AdjustmentReason.LostOrStolen, productId, -5)),
        };

        var outcomes = await Task.WhenAll(docs.Select(async d =>
        {
            try
            {
                await _kit.Adjustments(Users.Inventory, s => s.ApproveAsync(d.StockAdjustmentId, d.RowVersion, Guid.NewGuid()));
                return "ok";
            }
            catch (DomainException ex) { return ex.Code; }
        }));

        Assert.Equal(1, outcomes.Count(o => o == "ok"));
        Assert.Equal(1, outcomes.Count(o => o == ErrorCodes.InsufficientStock));
        Assert.Equal(0m, await _kit.OnHandAsync(productId, main));
    }

    // ------------------------------------------------------------------ AT-07 fault injection

    [Fact]
    public async Task AT_07_fault_after_ledger_insert_during_an_adjustment_post_rolls_back_everything()
    {
        var main = await Main();
        var productId = await _kit.Data.CreateProductAsync();
        var draft = await _kit.Adjustments(Users.Inventory, s => s.CreateAsync(Change(main, AdjustmentReason.OpeningStock, productId, 10, 4m)));
        var key = Guid.NewGuid();

        await using (var scope = await factory.ScopeForAsync(Users.Inventory))
        {
            var engine = ActivatorUtilities.CreateInstance<PostingService>(scope.ServiceProvider,
                new object[] { new IPostingFaultInjector[] { new ThrowingInjector() } });
            var service = ActivatorUtilities.CreateInstance<StockAdjustmentService>(scope.ServiceProvider, engine);
            await Assert.ThrowsAsync<InjectedFault>(() => service.SubmitAsync(draft.StockAdjustmentId, draft.RowVersion, key));
        }

        Assert.Empty(await _kit.Data.LedgerAsync(productId));
        Assert.Null(await _kit.Data.BalanceAsync(productId, main));
        var product = await _kit.Data.ProductAsync(productId);
        Assert.Equal(0m, product.AverageCost);
        Assert.False(product.HasTransactions);
        var after = await _kit.Adjustments(Users.Inventory, s => s.GetAsync(draft.StockAdjustmentId));
        Assert.Equal(AdjustmentStatus.Draft, after.Status);
        Assert.Null(after.SubmittedAt);
        Assert.Equal(draft.RowVersion, after.RowVersion);
        Assert.False(await _kit.Data.QueryAsync(db => db.IdempotencyRecords.AnyAsync(r => r.IdempotencyKey == key)));
        Assert.False(await _kit.Data.QueryAsync(db => db.StockPostings.AnyAsync(p => p.IdempotencyKey == key)));

        // The same key works afterwards with the real engine.
        var posted = await _kit.Adjustments(Users.Inventory, s => s.SubmitAsync(draft.StockAdjustmentId, draft.RowVersion, key));
        Assert.Equal(AdjustmentStatus.Posted, posted.Status);
    }

    // ------------------------------------------------------------------ reversal, idempotency, versions, audit

    [Fact]
    public async Task Reversal_of_a_posted_adjustment_writes_offsetting_rows_and_needs_Reversals_Post()
    {
        var main = await Main();
        var productId = await _kit.Data.CreateProductAsync();
        await _kit.OpeningStockAsync(productId, main, 10, 1m);
        var posted = await _kit.CreateAndSubmitAsync(Users.Warehouse, Change(main, AdjustmentReason.Found, productId, 2));
        Assert.Equal(12m, await _kit.OnHandAsync(productId, main));

        Assert.Equal(ErrorCodes.Forbidden,
            await CodeOf(() => _kit.Adjustments(Users.Warehouse, s => s.ReverseAsync(posted.StockAdjustmentId, "wrong", posted.RowVersion, Guid.NewGuid()))));
        Assert.Equal(ErrorCodes.ValidationFailed,
            await CodeOf(() => _kit.Adjustments(Users.Inventory, s => s.ReverseAsync(posted.StockAdjustmentId, "", posted.RowVersion, Guid.NewGuid()))));
        var reversed = await _kit.Adjustments(Users.Inventory, s => s.ReverseAsync(posted.StockAdjustmentId, "Entered twice", posted.RowVersion, Guid.NewGuid()));

        Assert.Equal(AdjustmentStatus.Reversed, reversed.Status);
        Assert.Equal("Entered twice", reversed.ReverseReason);
        Assert.Empty(reversed.AllowedActions);
        Assert.Equal(10m, await _kit.OnHandAsync(productId, main));
        var rows = (await _kit.Data.LedgerAsync(productId)).Where(t => t.SourceType == PostingSourceType.StockAdjustment && t.SourceId == posted.StockAdjustmentId).ToList();
        Assert.Equal(2, rows.Count);
        Assert.Equal(-2m, rows[1].Quantity);
        Assert.Equal(rows[0].StockTransactionId, rows[1].ReversesTransactionId);
        Assert.Equal(ErrorCodes.InvalidTransition,
            await CodeOf(() => _kit.Adjustments(Users.Inventory, s => s.ReverseAsync(posted.StockAdjustmentId, "again", reversed.RowVersion, Guid.NewGuid()))));
    }

    [Fact]
    public async Task Submit_is_idempotent_same_key_replays_and_posts_once()
    {
        var main = await Main();
        var productId = await _kit.Data.CreateProductAsync();
        await _kit.OpeningStockAsync(productId, main, 1, 1m);
        var draft = await _kit.Adjustments(Users.Warehouse, s => s.CreateAsync(Change(main, AdjustmentReason.Found, productId, 1)));
        var key = Guid.NewGuid();

        var first = await _kit.Adjustments(Users.Warehouse, s => s.SubmitAsync(draft.StockAdjustmentId, draft.RowVersion, key));
        var replay = await _kit.Adjustments(Users.Warehouse, s => s.SubmitAsync(draft.StockAdjustmentId, draft.RowVersion, key));

        Assert.Equal(first.RowVersion, replay.RowVersion);
        Assert.Equal(AdjustmentStatus.Posted, replay.Status);
        Assert.Equal(2m, await _kit.OnHandAsync(productId, main));
        Assert.Equal(ErrorCodes.IdempotencyMismatch,
            await CodeOf(() => _kit.Adjustments(Users.Warehouse, s => s.SubmitAsync(draft.StockAdjustmentId, [1, 2, 3], key))));
    }

    [Fact]
    public async Task Stale_row_version_is_a_version_conflict()
    {
        var main = await Main();
        var productId = await _kit.Data.CreateProductAsync(averageCost: 1m);
        var draft = await _kit.Adjustments(Users.Warehouse, s => s.CreateAsync(Change(main, AdjustmentReason.Found, productId, 1)));
        var saved = await _kit.Adjustments(Users.Warehouse, s => s.UpdateAsync(draft.StockAdjustmentId,
            Change(main, AdjustmentReason.Found, productId, 2) with { RowVersion = draft.RowVersion }));
        Assert.Equal(2m, saved.Lines.Single().QuantityChange);
        Assert.Equal(draft.Lines.Single().StockAdjustmentItemId, saved.Lines.Single().StockAdjustmentItemId);

        Assert.Equal(ErrorCodes.VersionConflict, await CodeOf(() => _kit.Adjustments(Users.Warehouse, s => s.UpdateAsync(draft.StockAdjustmentId,
            Change(main, AdjustmentReason.Found, productId, 3) with { RowVersion = draft.RowVersion }))));
        Assert.Equal(ErrorCodes.VersionConflict,
            await CodeOf(() => _kit.Adjustments(Users.Warehouse, s => s.SubmitAsync(draft.StockAdjustmentId, draft.RowVersion, Guid.NewGuid()))));
    }

    [Fact]
    public async Task Draft_actions_cancel_delete_and_every_action_is_audited()
    {
        var main = await Main();
        var productId = await _kit.Data.CreateProductAsync(averageCost: 1m);
        var draft = await _kit.Adjustments(Users.Warehouse, s => s.CreateAsync(Change(main, AdjustmentReason.Found, productId, 1)));
        Assert.Equal([AdjustmentActions.Edit, AdjustmentActions.Delete, AdjustmentActions.Submit, AdjustmentActions.Cancel], draft.AllowedActions);
        Assert.Empty((await _kit.Adjustments(Users.Viewer, s => s.GetAsync(draft.StockAdjustmentId))).AllowedActions);
        Assert.Equal(ErrorCodes.Forbidden,
            await CodeOf(() => _kit.Adjustments(Users.Inventory, s => s.DeleteAsync(draft.StockAdjustmentId, draft.RowVersion)))); // not the creator

        var cancelled = await _kit.Adjustments(Users.Warehouse, s => s.CancelAsync(draft.StockAdjustmentId, "Not needed", draft.RowVersion));
        Assert.Equal(AdjustmentStatus.Cancelled, cancelled.Status);
        Assert.Equal(ErrorCodes.InvalidTransition,
            await CodeOf(() => _kit.Adjustments(Users.Warehouse, s => s.SubmitAsync(draft.StockAdjustmentId, cancelled.RowVersion, Guid.NewGuid()))));

        var other = await _kit.Adjustments(Users.Warehouse, s => s.CreateAsync(Change(main, AdjustmentReason.Found, productId, 1)));
        await _kit.Adjustments(Users.Warehouse, s => s.DeleteAsync(other.StockAdjustmentId, other.RowVersion));
        Assert.Equal(ErrorCodes.NotFound, await CodeOf(() => _kit.Adjustments(Users.Warehouse, s => s.GetAsync(other.StockAdjustmentId))));

        var actions = await _kit.Data.QueryAsync(db => db.AuditLogs.Where(a => a.EntityType == StockAdjustmentService.EntityType
                && (a.EntityId == draft.StockAdjustmentId.ToString() || a.EntityId == other.StockAdjustmentId.ToString()))
            .Select(a => a.Action).ToListAsync());
        Assert.Contains(AuditActions.Create, actions);
        Assert.Contains(AuditActions.Cancel, actions);
        Assert.Contains(AuditActions.Delete, actions);
    }

    private sealed class InjectedFault : Exception;

    private sealed class ThrowingInjector : IPostingFaultInjector
    {
        public Task AfterLedgerInsertAsync(long stockPostingId, CancellationToken cancellationToken) => throw new InjectedFault();
    }
}
