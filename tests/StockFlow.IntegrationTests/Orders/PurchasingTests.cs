using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Purchasing.Contracts;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Inventory;
using StockFlow.Domain.Workflows;
using StockFlow.IntegrationTests.Infrastructure;
using static StockFlow.IntegrationTests.Orders.OrderTestKit;

namespace StockFlow.IntegrationTests.Orders;

/// <summary>Purchase orders and goods receipts through the real services (M6; BR-PUR-*, AT-06, 09..12, 14..16).</summary>
[Collection(OrdersCollection.Name)]
public class PurchasingTests(StockFlowWebFactory factory)
{
    private readonly OrderTestKit kit = new(factory);

    [Fact]
    public async Task AT_16_line_amounts_and_totals_are_computed_by_the_server()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        var supplier = await kit.SupplierAsync();

        var po = await kit.Po(Users.Purchasing, s => s.CreateAsync(PoRequest(supplier, main, (product, 3m, 3.3333m, 10m, 15m))));

        var line = Assert.Single(po.Lines);
        Assert.Equal(10.00m, line.GrossAmount);
        Assert.Equal(1.00m, line.DiscountAmount);
        Assert.Equal(1.35m, line.TaxAmount);
        Assert.Equal(10.35m, line.LineTotal);
        Assert.Equal((10.00m, 1.00m, 1.35m, 10.35m), (po.SubTotal, po.DiscountTotal, po.TaxTotal, po.GrandTotal));
        Assert.Equal(PurchaseOrderStatus.Draft, po.Status);
        Assert.Matches(@"^PO-\d{4}-\d{5}$", po.PoNumber);
        Assert.Contains(DocumentActions.Submit, po.AllowedActions);
        Assert.Contains(DocumentActions.Delete, po.AllowedActions);
        Assert.DoesNotContain(OrderDocumentActions.Print, po.AllowedActions);
        Assert.Equal(1, await kit.CountAsync<AuditLog>(q => q.Where(a => a.EntityType == "PurchaseOrder" && a.EntityId == po.PurchaseOrderId.ToString() && a.Action == AuditActions.Create)));
    }

    [Fact]
    public async Task BR_PUR_02_tax_defaults_from_settings_and_one_line_per_product()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        var supplier = await kit.SupplierAsync();
        await kit.WithSettingsAsync(null, null, async () =>
        {
            var request = new PurchaseOrderSaveRequest
            {
                SupplierId = supplier, WarehouseId = main,
                Lines = [new PurchaseOrderLineRequest { ProductId = product, Quantity = 1, UnitPrice = 100 }],
            };
            var po = await kit.Po(Users.Purchasing, s => s.CreateAsync(request));
            Assert.Equal(7.5m, po.Lines[0].TaxRatePercent);

            var duplicate = request with { Lines = [.. request.Lines, new PurchaseOrderLineRequest { ProductId = product, Quantity = 2, UnitPrice = 1 }] };
            var ex = await FailsAsync(() => kit.Po(Users.Purchasing, s => s.CreateAsync(duplicate)), ErrorCodes.ValidationFailed);
            Assert.Contains(ex.Errors, e => e.Field == "lines[1].productId");
        }, defaultTax: 7.5m);
    }

    [Fact]
    public async Task AT_15_submit_auto_approves_up_to_the_threshold_and_waits_above_it()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        await kit.WithSettingsAsync(5000m, null, async () =>
        {
            var below = await kit.DraftPoAsync(main, (product, 1m, 4999.99m));
            var above = await kit.DraftPoAsync(main, (product, 1m, 5000.01m));

            below = await kit.Po(Users.Purchasing, s => s.SubmitAsync(below.PurchaseOrderId, below.RowVersion));
            above = await kit.Po(Users.Purchasing, s => s.SubmitAsync(above.PurchaseOrderId, above.RowVersion));

            Assert.Equal(PurchaseOrderStatus.Approved, below.Status);
            Assert.True(below.IsAutoApproved);
            Assert.Equal(PurchaseOrderStatus.Submitted, above.Status);
            Assert.False(above.IsAutoApproved);
            Assert.Equal(1, await kit.CountAsync<AuditLog>(q => q.Where(a => a.EntityType == "PurchaseOrder" && a.EntityId == below.PurchaseOrderId.ToString() && a.Action == AuditActions.AutoApprove)));
            Assert.Equal(0, await kit.CountAsync<AuditLog>(q => q.Where(a => a.EntityType == "PurchaseOrder" && a.EntityId == above.PurchaseOrderId.ToString() && a.Action == AuditActions.AutoApprove)));

            // The submitter does not get approve; another approver does.
            Assert.DoesNotContain(DocumentActions.Approve, above.AllowedActions);
            var asApprover = await kit.Po(Users.Inventory, s => s.GetAsync(above.PurchaseOrderId));
            Assert.Contains(DocumentActions.Approve, asApprover.AllowedActions);
            Assert.Contains(DocumentActions.Reject, asApprover.AllowedActions);
        });
    }

    [Fact]
    public async Task AT_10_a_user_cannot_approve_a_po_they_submitted()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        var supplier = await kit.SupplierAsync();
        // The Inventory Manager creates and submits (data arranged directly: no default role holds both Create and Approve).
        int id;
        await using (var scope = await factory.ScopeForAsync(Users.Inventory))
        {
            var db = factory.Db(scope);
            var po = new Domain.Purchasing.PurchaseOrder
            {
                PoNumber = "PX" + Unique(12), SupplierId = supplier, WarehouseId = main, OrderDate = DateOnly.FromDateTime(DateTime.UtcNow),
                Items = [new Domain.Purchasing.PurchaseOrderItem { LineNumber = 1, ProductId = product, QuantityOrdered = 1, UnitPrice = 1_000_000m }],
            };
            db.PurchaseOrders.Add(po);
            await db.SaveChangesAsync();
            po.Submit(po.CreatedBy, DateTime.UtcNow, approvalThreshold: 0m);
            await db.SaveChangesAsync();
            id = po.PurchaseOrderId;
        }

        var dto = await kit.Po(Users.Inventory, s => s.GetAsync(id));
        Assert.Equal(PurchaseOrderStatus.Submitted, dto.Status);
        Assert.DoesNotContain(DocumentActions.Approve, dto.AllowedActions);
        await FailsAsync(() => kit.Po(Users.Inventory, s => s.ApproveAsync(id, dto.RowVersion)), ErrorCodes.SelfApproval);
        await FailsAsync(() => kit.Po(Users.Inventory, s => s.RejectAsync(id, "no", dto.RowVersion)), ErrorCodes.SelfApproval);

        var approved = await kit.Po(Users.Admin, s => s.ApproveAsync(id, dto.RowVersion));
        Assert.Equal(PurchaseOrderStatus.Approved, approved.Status);
    }

    [Fact]
    public async Task Rejected_po_returns_to_draft_with_the_reason_and_who_rejected()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        await kit.WithSettingsAsync(10m, null, async () =>
        {
            var po = await kit.DraftPoAsync(main, (product, 5m, 100m));
            po = await kit.Po(Users.Purchasing, s => s.SubmitAsync(po.PurchaseOrderId, po.RowVersion));
            await FailsAsync(() => kit.Po(Users.Inventory, s => s.RejectAsync(po.PurchaseOrderId, " ", po.RowVersion)), ErrorCodes.ValidationFailed);

            var rejected = await kit.Po(Users.Inventory, s => s.RejectAsync(po.PurchaseOrderId, "Wrong supplier", po.RowVersion));

            Assert.Equal(PurchaseOrderStatus.Draft, rejected.Status);
            Assert.Equal("Wrong supplier", rejected.RejectedReason);
            Assert.NotNull(rejected.RejectedAt);
            Assert.False(string.IsNullOrEmpty(rejected.RejectedByName));
            await FailsAsync(() => kit.As<IPurchaseOrderService>(Users.Purchasing, s => s.DeleteAsync(po.PurchaseOrderId, rejected.RowVersion)), ErrorCodes.InvalidTransition); // submitted before
        });
    }

    [Fact]
    public async Task Draft_po_can_be_edited_and_deleted_by_its_creator_only_and_stale_versions_conflict()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var (p1, p2, p3) = (await kit.ProductAsync(), await kit.ProductAsync(), await kit.ProductAsync());
        var po = await kit.DraftPoAsync(main, (p1, 1m, 10m), (p2, 2m, 10m));

        // Reorder, drop and add lines in one update.
        var update = new PurchaseOrderSaveRequest
        {
            SupplierId = po.SupplierId, WarehouseId = main, RowVersion = po.RowVersion, Notes = "Edited",
            Lines =
            [
                new() { PurchaseOrderLineId = po.Lines[1].PurchaseOrderLineId, ProductId = p2, Quantity = 4, UnitPrice = 10, TaxRatePercent = 0 },
                new() { ProductId = p3, Quantity = 1, UnitPrice = 5, TaxRatePercent = 0 },
                new() { ProductId = p1, Quantity = 1, UnitPrice = 10, TaxRatePercent = 0 },
            ],
        };
        var edited = await kit.Po(Users.Purchasing, s => s.UpdateAsync(po.PurchaseOrderId, update));
        Assert.Equal([p2, p3, p1], edited.Lines.Select(l => l.ProductId));
        Assert.Equal(55m, edited.GrandTotal);
        Assert.Equal("Edited", edited.Notes);

        await FailsAsync(() => kit.Po(Users.Purchasing, s => s.UpdateAsync(po.PurchaseOrderId, update)), ErrorCodes.VersionConflict);

        await kit.Po(Users.Purchasing, async s => { await s.DeleteAsync(po.PurchaseOrderId, edited.RowVersion); return true; });
        await FailsAsync(() => kit.Po(Users.Purchasing, s => s.GetAsync(po.PurchaseOrderId)), ErrorCodes.NotFound);
    }

    [Fact]
    public async Task AT_09_inactive_product_is_refused_on_the_po_and_at_posting()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var inactive = await kit.ProductAsync();
        await kit.SetProductActiveAsync(inactive, false);
        var supplier = await kit.SupplierAsync();

        var ex = await FailsAsync(() => kit.Po(Users.Purchasing, s => s.CreateAsync(PoRequest(supplier, main, (inactive, 1m, 1m, 0m, 0m)))), ErrorCodes.InactiveReference);
        Assert.Contains(ex.Errors, e => e.Field == "lines[0].productId");

        // Active when ordered and received as a draft, inactive when the receipt posts.
        var product = await kit.ProductAsync();
        var po = await kit.ApprovedPoAsync(main, (product, 10m, 2m));
        var draft = await kit.DraftReceiptAsync(po, Users.Inventory, (po.Lines[0].PurchaseOrderLineId, 10m));
        await kit.SetProductActiveAsync(product, false);
        try
        {
            await FailsAsync(() => kit.Grn(Users.Inventory, s => s.PostAsync(draft.GoodsReceiptId, draft.RowVersion, Guid.NewGuid())), ErrorCodes.InactiveReference);
            var after = await kit.Grn(Users.Inventory, s => s.GetAsync(draft.GoodsReceiptId));
            Assert.Equal(PostedDocumentStatus.Draft, after.Status);
            Assert.Equal((0m, 0m), await kit.BalanceAsync(product, main));
        }
        finally
        {
            await kit.SetProductActiveAsync(product, true);
        }
    }

    [Fact]
    public async Task Inactive_supplier_is_refused()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        var supplier = await kit.SupplierAsync();
        await using (var scope = await factory.ScopeForAsync(Users.Admin))
            await factory.Db(scope).Suppliers.Where(s => s.SupplierId == supplier).ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false));

        var ex = await FailsAsync(() => kit.Po(Users.Purchasing, s => s.CreateAsync(PoRequest(supplier, main, (product, 1m, 1m, 0m, 0m)))), ErrorCodes.InactiveReference);
        Assert.Contains(ex.Errors, e => e.Field == "supplierId");
    }

    [Fact]
    public async Task Receipt_posts_stock_at_the_net_price_updates_average_cost_and_the_po_status()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        var supplier = await kit.SupplierAsync();
        var po = await kit.Po(Users.Purchasing, s => s.CreateAsync(PoRequest(supplier, main, (product, 10m, 5m, 10m, 20m))));
        po = await kit.Po(Users.Purchasing, s => s.SubmitAsync(po.PurchaseOrderId, po.RowVersion));
        Assert.Contains(OrderDocumentActions.Print, po.AllowedActions);

        var template = await kit.Grn(Users.Warehouse, s => s.GetNewAsync(po.PurchaseOrderId));
        Assert.Equal(0, template.GoodsReceiptId);
        Assert.Equal(10m, template.Lines[0].MaxReceivableQuantity);

        var receipt = await kit.ReceiveAsync(po, (po.Lines[0].PurchaseOrderLineId, 4m));

        Assert.Equal(PostedDocumentStatus.Posted, receipt.Status);
        Assert.Equal(4.5m, receipt.Lines[0].UnitCost); // BR-COST-03: 5 × (1 − 10 %), tax excluded
        Assert.NotNull(receipt.StockPostingId);
        Assert.Equal(PurchaseOrderStatus.PartiallyReceived, receipt.PurchaseOrderStatus);
        Assert.Equal((4m, 0m), await kit.BalanceAsync(product, main));
        Assert.Equal(4.5m, await kit.AverageCostAsync(product));

        var reread = await kit.Po(Users.Purchasing, s => s.GetAsync(po.PurchaseOrderId));
        Assert.Equal(4m, reread.Lines[0].QuantityReceived);
        Assert.Equal(6m, reread.Lines[0].QuantityOutstanding);
        Assert.Single(reread.Receipts);

        var rest = await kit.ReceiveAsync(reread, (po.Lines[0].PurchaseOrderLineId, 6m));
        Assert.Equal(PurchaseOrderStatus.FullyReceived, rest.PurchaseOrderStatus); // BR-PUR-08
        var list = await kit.Po(Users.Purchasing, s => s.ListAsync(new PurchaseOrderFilter { SupplierId = supplier }, new()));
        Assert.Equal(100m, Assert.Single(list.Items).ReceivedPercent);
    }

    [Fact]
    public async Task AT_11_receipt_tolerance_0_and_5_percent()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        await kit.WithSettingsAsync(null, 0m, async () =>
        {
            var po = await kit.ApprovedPoAsync(main, (product, 100m, 1m));
            var lineId = po.Lines[0].PurchaseOrderLineId;
            var ex = await FailsAsync(() => kit.DraftReceiptAsync(po, Users.Inventory, (lineId, 101m)), ErrorCodes.OverReceipt);
            Assert.Contains(ex.Errors, e => e.Field == $"lines[{lineId}].quantity");
            Assert.IsType<StockFlow.Application.Common.OverReceiptDetails>(ex.Details);
        });
        await kit.WithSettingsAsync(null, 5m, async () =>
        {
            var po = await kit.ApprovedPoAsync(main, (product, 100m, 1m));
            var lineId = po.Lines[0].PurchaseOrderLineId;
            await FailsAsync(() => kit.DraftReceiptAsync(po, Users.Inventory, (lineId, 105.0001m)), ErrorCodes.OverReceipt);
            var receipt = await kit.ReceiveAsync(po, (lineId, 105m));
            Assert.Equal(PostedDocumentStatus.Posted, receipt.Status);
            Assert.Equal(PurchaseOrderStatus.FullyReceived, receipt.PurchaseOrderStatus);
        });
    }

    [Fact]
    public async Task Over_receipt_is_checked_again_at_posting_against_the_current_po()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        await kit.WithSettingsAsync(null, 0m, async () =>
        {
            var po = await kit.ApprovedPoAsync(main, (product, 10m, 1m));
            var lineId = po.Lines[0].PurchaseOrderLineId;
            var first = await kit.DraftReceiptAsync(po, Users.Inventory, (lineId, 6m));
            var second = await kit.DraftReceiptAsync(po, Users.Inventory, (lineId, 6m));
            await kit.Grn(Users.Inventory, s => s.PostAsync(first.GoodsReceiptId, first.RowVersion, Guid.NewGuid()));
            await FailsAsync(() => kit.Grn(Users.Inventory, s => s.PostAsync(second.GoodsReceiptId, second.RowVersion, Guid.NewGuid())), ErrorCodes.OverReceipt);
        });
    }

    [Fact]
    public async Task AT_06_posting_a_posted_receipt_again_with_a_new_key_is_409_already_posted()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        var po = await kit.ApprovedPoAsync(main, (product, 5m, 1m));
        var draft = await kit.DraftReceiptAsync(po, Users.Inventory, (po.Lines[0].PurchaseOrderLineId, 5m));
        await kit.Grn(Users.Inventory, s => s.PostAsync(draft.GoodsReceiptId, draft.RowVersion, Guid.NewGuid()));

        await FailsAsync(() => kit.Grn(Users.Inventory, s => s.PostAsync(draft.GoodsReceiptId, draft.RowVersion, Guid.NewGuid())), ErrorCodes.AlreadyPosted);

        Assert.Equal((5m, 0m), await kit.BalanceAsync(product, main));
        Assert.Equal(1, await kit.CountAsync<StockPosting>(q => q.Where(p => p.SourceType == PostingSourceType.GoodsReceipt && p.SourceId == draft.GoodsReceiptId)));
    }

    [Fact]
    public async Task Idempotent_post_same_key_returns_the_same_result_without_posting_twice()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        var po = await kit.ApprovedPoAsync(main, (product, 5m, 1m));
        var draft = await kit.DraftReceiptAsync(po, Users.Inventory, (po.Lines[0].PurchaseOrderLineId, 5m));
        var key = Guid.NewGuid();

        var first = await kit.Grn(Users.Inventory, s => s.PostAsync(draft.GoodsReceiptId, draft.RowVersion, key));
        var replay = await kit.Grn(Users.Inventory, s => s.PostAsync(draft.GoodsReceiptId, draft.RowVersion, key));

        Assert.Equal(first.StockPostingId, replay.StockPostingId);
        Assert.Equal(first.RowVersion, replay.RowVersion);
        Assert.Equal((5m, 0m), await kit.BalanceAsync(product, main));
        Assert.Equal(1, await kit.CountAsync<StockTransaction>(q => q.Where(t => t.SourceType == PostingSourceType.GoodsReceipt && t.SourceId == draft.GoodsReceiptId)));

    }

    [Fact]
    public async Task Same_key_for_another_document_is_idempotency_mismatch()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        var po = await kit.ApprovedPoAsync(main, (product, 10m, 1m));
        var a = await kit.DraftReceiptAsync(po, Users.Inventory, (po.Lines[0].PurchaseOrderLineId, 2m));
        var b = await kit.DraftReceiptAsync(po, Users.Inventory, (po.Lines[0].PurchaseOrderLineId, 3m));
        var key = Guid.NewGuid();
        await kit.Grn(Users.Inventory, s => s.PostAsync(a.GoodsReceiptId, a.RowVersion, key));

        await FailsAsync(() => kit.Grn(Users.Inventory, s => s.PostAsync(b.GoodsReceiptId, b.RowVersion, key)), ErrorCodes.IdempotencyMismatch);
    }

    [Fact]
    public async Task Receipt_reversal_recalculates_po_quantities_and_status()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        var po = await kit.ApprovedPoAsync(main, (product, 10m, 3m));
        var receipt = await kit.ReceiveAsync(po, (po.Lines[0].PurchaseOrderLineId, 4m));
        Assert.Contains(DocumentActions.Reverse, (await kit.Grn(Users.Inventory, s => s.GetAsync(receipt.GoodsReceiptId))).AllowedActions);
        Assert.DoesNotContain(DocumentActions.Reverse, (await kit.Grn(Users.Warehouse, s => s.GetAsync(receipt.GoodsReceiptId))).AllowedActions);

        await FailsAsync(() => kit.Grn(Users.Warehouse, s => s.ReverseAsync(receipt.GoodsReceiptId, "x", receipt.RowVersion, Guid.NewGuid())), ErrorCodes.Forbidden);
        var reversed = await kit.Grn(Users.Inventory, s => s.ReverseAsync(receipt.GoodsReceiptId, "Wrong delivery", receipt.RowVersion, Guid.NewGuid()));

        Assert.Equal(PostedDocumentStatus.Reversed, reversed.Status);
        Assert.Equal("Wrong delivery", reversed.ReverseReason);
        Assert.Equal(PurchaseOrderStatus.Approved, reversed.PurchaseOrderStatus);
        var reread = await kit.Po(Users.Purchasing, s => s.GetAsync(po.PurchaseOrderId));
        Assert.Equal(0m, reread.Lines[0].QuantityReceived);
        Assert.Equal((0m, 0m), await kit.BalanceAsync(product, main));
        await FailsAsync(() => kit.Grn(Users.Inventory, s => s.ReverseAsync(receipt.GoodsReceiptId, "again", reversed.RowVersion, Guid.NewGuid())), ErrorCodes.InvalidTransition);
    }

    [Fact]
    public async Task AT_12_reversing_a_receipt_whose_stock_was_dispatched_is_insufficient_stock()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        var (po, receipt) = await kit.StockAsync(main, product, 10m);
        var so = await kit.ConfirmedSoAsync(main, (product, 8m));
        await kit.DispatchAsync(so, (so.Lines[0].SalesOrderLineId, 8m));

        var ex = await FailsAsync(() => kit.Grn(Users.Inventory, s => s.ReverseAsync(receipt.GoodsReceiptId, "Supplier error", receipt.RowVersion, Guid.NewGuid())),
            ErrorCodes.InsufficientStock);

        Assert.NotEmpty(Assert.IsAssignableFrom<IReadOnlyList<InsufficientStockLine>>(ex.Details));
        Assert.Equal((2m, 0m), await kit.BalanceAsync(product, main));
        Assert.Equal(PostedDocumentStatus.Posted, (await kit.Grn(Users.Inventory, s => s.GetAsync(receipt.GoodsReceiptId))).Status);
        Assert.Equal(PurchaseOrderStatus.FullyReceived, (await kit.Po(Users.Inventory, s => s.GetAsync(po.PurchaseOrderId))).Status);
    }

    [Fact]
    public async Task BR_PUR_09_cancel_only_without_receipts_and_with_a_reason()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        var po = await kit.ApprovedPoAsync(main, (product, 10m, 1m));
        Assert.Contains(DocumentActions.Cancel, (await kit.Po(Users.Purchasing, s => s.GetAsync(po.PurchaseOrderId))).AllowedActions);

        await FailsAsync(() => kit.Po(Users.Purchasing, s => s.CancelAsync(po.PurchaseOrderId, "", po.RowVersion)), ErrorCodes.ValidationFailed);
        var cancelled = await kit.Po(Users.Purchasing, s => s.CancelAsync(po.PurchaseOrderId, "Not needed", po.RowVersion));
        Assert.Equal(PurchaseOrderStatus.Cancelled, cancelled.Status);
        Assert.Equal("Not needed", cancelled.CancelReason);
        Assert.Empty(cancelled.AllowedActions.Except([OrderDocumentActions.Print]));

        var received = await kit.ApprovedPoAsync(main, (product, 10m, 1m));
        await kit.ReceiveAsync(received, (received.Lines[0].PurchaseOrderLineId, 1m));
        var partial = await kit.Po(Users.Purchasing, s => s.GetAsync(received.PurchaseOrderId));
        Assert.DoesNotContain(DocumentActions.Cancel, partial.AllowedActions);
        await FailsAsync(() => kit.Po(Users.Purchasing, s => s.CancelAsync(partial.PurchaseOrderId, "Too late", partial.RowVersion)), ErrorCodes.InvalidTransition);
    }

    [Fact]
    public async Task BR_PUR_10_short_close_partially_received_then_no_more_receipts()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        var po = await kit.ApprovedPoAsync(main, (product, 10m, 1m));
        await FailsAsync(() => kit.Po(Users.Inventory, s => s.CloseAsync(po.PurchaseOrderId, "Early", po.RowVersion)), ErrorCodes.InvalidTransition);
        var receipt = await kit.ReceiveAsync(po, (po.Lines[0].PurchaseOrderLineId, 4m));
        var partial = await kit.Po(Users.Inventory, s => s.GetAsync(po.PurchaseOrderId));
        Assert.Contains(DocumentActions.Close, partial.AllowedActions);

        var closed = await kit.Po(Users.Inventory, s => s.CloseAsync(po.PurchaseOrderId, "Supplier discontinued", partial.RowVersion));

        Assert.Equal(PurchaseOrderStatus.Closed, closed.Status);
        Assert.Equal("Supplier discontinued", closed.CloseReason);
        Assert.DoesNotContain(DocumentActions.CreateReceipt, closed.AllowedActions);
        await FailsAsync(() => kit.Grn(Users.Inventory, s => s.GetNewAsync(po.PurchaseOrderId)), ErrorCodes.InvalidTransition);
        await FailsAsync(() => kit.DraftReceiptAsync(closed, Users.Inventory, (po.Lines[0].PurchaseOrderLineId, 1m)), ErrorCodes.InvalidTransition);
        // BR-PUR-11: no reversal while the PO is Closed.
        var posted = await kit.Grn(Users.Inventory, s => s.GetAsync(receipt.GoodsReceiptId));
        Assert.DoesNotContain(DocumentActions.Reverse, posted.AllowedActions);
        await FailsAsync(() => kit.Grn(Users.Inventory, s => s.ReverseAsync(receipt.GoodsReceiptId, "x", posted.RowVersion, Guid.NewGuid())), ErrorCodes.InvalidTransition);
    }

    [Fact]
    public async Task AT_14_documents_of_an_unassigned_warehouse_read_as_not_found()
    {
        var north = await kit.WarehouseIdAsync("NORTH");
        var product = await kit.ProductAsync();
        var po = await kit.ApprovedPoAsync(north, (product, 3m, 1m));
        var receipt = await kit.ReceiveAsync(po, (po.Lines[0].PurchaseOrderLineId, 1m));

        await FailsAsync(() => kit.Po(Users.Warehouse, s => s.GetAsync(po.PurchaseOrderId)), ErrorCodes.NotFound);
        await FailsAsync(() => kit.Grn(Users.Warehouse, s => s.GetAsync(receipt.GoodsReceiptId)), ErrorCodes.NotFound);
        await FailsAsync(() => kit.Grn(Users.Warehouse, s => s.GetNewAsync(po.PurchaseOrderId)), ErrorCodes.NotFound);
        var list = await kit.Po(Users.Warehouse, s => s.ListAsync(new PurchaseOrderFilter { SupplierId = po.SupplierId }, new()));
        Assert.Empty(list.Items);

        Assert.Equal(po.PoNumber, (await kit.Po(Users.Warehouse2, s => s.GetAsync(po.PurchaseOrderId))).PoNumber);
    }

    [Fact]
    public async Task Supplier_open_orders_tab_and_inventory_open_po_quantity_read_the_real_orders()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        var po = await kit.ApprovedPoAsync(main, (product, 12m, 1m));

        var orders = await kit.As<StockFlow.Application.MasterData.Partners.ISupplierService, StockFlow.Application.Common.PagedResult<StockFlow.Application.MasterData.Partners.PartnerOrderListItemDto>>(
            Users.Purchasing, s => s.GetPurchaseOrdersAsync(po.SupplierId, new()));
        var row = Assert.Single(orders.Items);
        Assert.Equal(po.PoNumber, row.Number);
        Assert.True(row.IsOpen);

        var openOrders = await kit.As<StockFlow.Application.Inventory.IInventoryQueryService, StockFlow.Application.Inventory.ProductOpenOrdersDto>(
            Users.Inventory, s => s.GetProductOpenOrdersAsync(product));
        Assert.Equal(12m, Assert.Single(openOrders.Warehouses, w => w.WarehouseId == main).OpenPurchaseQuantity);
    }
}
