using StockFlow.Application.Common;
using StockFlow.Application.Purchasing.Contracts;
using StockFlow.Application.Security;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Workflows;
using StockFlow.Web.Mocks;

namespace StockFlow.UnitTests.Mocks;

/// <summary>The purchasing mocks behave like the spec (02-workflows, BR-PUR) so screens can be reviewed on them.</summary>
public class PurchasingMockTests
{
    private readonly OrderMockTestKit _kit = new();

    private static PurchaseOrderSaveRequest Draft(params (int ProductId, decimal Qty, decimal Price)[] lines) => new()
    {
        SupplierId = 9101,
        WarehouseId = 1,
        ExpectedDate = new DateOnly(2026, 12, 20),
        Lines = lines.Select(l => new PurchaseOrderLineRequest { ProductId = l.ProductId, Quantity = l.Qty, UnitPrice = l.Price, TaxRatePercent = 15 }).ToList(),
    };

    [Fact]
    public void Seed_covers_every_status_with_twenty_orders()
    {
        Assert.Equal(20, _kit.Store.PurchaseOrders.Count);
        Assert.Equal(Enum.GetValues<PurchaseOrderStatus>().ToHashSet(), _kit.Store.PurchaseOrders.Select(p => p.Status).ToHashSet());
        Assert.Equal(Enum.GetValues<PostedDocumentStatus>().ToHashSet(), _kit.Store.Receipts.Select(r => r.Status).ToHashSet());
    }

    [Fact]
    public async Task Mockup_PO_127_matches_the_design_and_actions_follow_permissions()
    {
        var id = _kit.PoId("PO-2026-00127");
        var asTom = await _kit.Po(FakeUser.Tom).GetAsync(id);
        var asPriya = await _kit.Po(FakeUser.Priya).GetAsync(id);

        Assert.Equal(PurchaseOrderStatus.PartiallyReceived, asTom.Status);
        Assert.Equal(7515.25m, asTom.GrandTotal);
        Assert.Equal(6535.00m, asTom.SubTotal);
        Assert.Equal(["GRN-2026-00411", "GRN-2026-00402"], asTom.Receipts.Select(r => r.GrnNumber));
        Assert.Equal("SKU-2201 × 6,000", asTom.Receipts[0].LinesSummary);
        Assert.Equal("Priya Nair", asTom.ApprovedByName);
        Assert.Equal([DocumentActions.CreateReceipt, OrderDocumentActions.Print], asTom.AllowedActions);
        Assert.Equal([DocumentActions.CreateReceipt, DocumentActions.Close, OrderDocumentActions.Print], asPriya.AllowedActions);
    }

    [Fact]
    public async Task Create_then_submit_at_or_below_threshold_is_auto_approved()
    {
        var service = _kit.Po(FakeUser.Marcus);
        var created = await service.CreateAsync(Draft((9001, 1000, 0.40m)));

        Assert.Equal("PO-2026-00132", created.PoNumber);
        Assert.Equal(PurchaseOrderStatus.Draft, created.Status);
        Assert.Equal(460.00m, created.GrandTotal); // 400 + 15 % tax
        Assert.Contains(DocumentActions.Submit, created.AllowedActions);
        Assert.Contains(DocumentActions.Delete, created.AllowedActions);

        var submitted = await service.SubmitAsync(created.PurchaseOrderId, created.RowVersion);
        Assert.Equal(PurchaseOrderStatus.Approved, submitted.Status);
        Assert.True(submitted.IsAutoApproved);
        Assert.Equal("Marcus Lee", submitted.ApprovedByName);
    }

    [Fact]
    public async Task Above_threshold_waits_for_an_approver_and_reject_needs_a_reason()
    {
        var marcus = _kit.Po(FakeUser.Marcus);
        var created = await marcus.CreateAsync(Draft((9001, 20000, 0.40m)));
        var submitted = await marcus.SubmitAsync(created.PurchaseOrderId, created.RowVersion);
        Assert.Equal(PurchaseOrderStatus.Submitted, submitted.Status);
        Assert.DoesNotContain(DocumentActions.Approve, submitted.AllowedActions);

        var priya = _kit.Po(FakeUser.Priya);
        var seen = await priya.GetAsync(created.PurchaseOrderId);
        Assert.Contains(DocumentActions.Approve, seen.AllowedActions);
        Assert.Contains(DocumentActions.Reject, seen.AllowedActions);

        var noReason = await Assert.ThrowsAnyAsync<DomainException>(() => priya.RejectAsync(seen.PurchaseOrderId, " ", seen.RowVersion));
        Assert.Equal(ErrorCodes.ValidationFailed, noReason.Code);

        var rejected = await priya.RejectAsync(seen.PurchaseOrderId, "Wrong supplier", seen.RowVersion);
        Assert.Equal(PurchaseOrderStatus.Draft, rejected.Status);
        Assert.Equal("Wrong supplier", rejected.RejectedReason);
        Assert.Equal("Priya Nair", rejected.RejectedByName);
        // Submitted once, so it can no longer be deleted (BR-GEN-03).
        Assert.DoesNotContain(DocumentActions.Delete, (await marcus.GetAsync(rejected.PurchaseOrderId)).AllowedActions);
    }

    [Fact]
    public async Task Creator_with_approve_permission_cannot_approve_own_order()
    {
        var both = new FakeUser(MockUsers.Marcus, "Marcus Lee", Roles.PurchaseManager, [Permissions.PurchaseOrdersApprove], 1, 2);
        var service = _kit.Po(both);
        var created = await service.CreateAsync(Draft((9001, 20000, 0.40m)));
        var submitted = await service.SubmitAsync(created.PurchaseOrderId, created.RowVersion);

        Assert.DoesNotContain(DocumentActions.Approve, submitted.AllowedActions);
        var ex = await Assert.ThrowsAnyAsync<DomainException>(() => service.ApproveAsync(submitted.PurchaseOrderId, submitted.RowVersion));
        Assert.Equal(ErrorCodes.SelfApproval, ex.Code);
    }

    [Fact]
    public async Task Stale_row_version_permission_and_scope_errors_use_the_api_codes()
    {
        var marcus = _kit.Po(FakeUser.Marcus);
        var draft = await marcus.GetAsync(_kit.PoId("PO-2026-00131"));
        var updated = await marcus.UpdateAsync(draft.PurchaseOrderId, Draft((9002, 10, 1m)) with { RowVersion = draft.RowVersion });
        Assert.NotEqual(draft.RowVersion, updated.RowVersion);

        var stale = await Assert.ThrowsAsync<AppException>(() => marcus.SubmitAsync(draft.PurchaseOrderId, draft.RowVersion));
        Assert.Equal(ErrorCodes.VersionConflict, stale.Code);

        var forbidden = await Assert.ThrowsAsync<AppException>(() => _kit.Po(FakeUser.Viewer).CreateAsync(Draft((9001, 1, 1m))));
        Assert.Equal(ErrorCodes.Forbidden, forbidden.Code);

        // PO-2026-00126 is at South Depot, outside Marcus's scope → 404.
        var notFound = await Assert.ThrowsAsync<AppException>(() => marcus.GetAsync(_kit.PoId("PO-2026-00126")));
        Assert.Equal(ErrorCodes.NotFound, notFound.Code);
        Assert.DoesNotContain((await marcus.ListAsync(new PurchaseOrderFilter(), new PageRequest(1, 100))).Items, p => p.WarehouseName == "South Depot");
    }

    [Fact]
    public async Task Validation_errors_are_field_level()
    {
        var ex = await Assert.ThrowsAsync<AppException>(() => _kit.Po(FakeUser.Marcus).CreateAsync(new PurchaseOrderSaveRequest
        {
            WarehouseId = 1,
            Lines = [new() { ProductId = 9001, Quantity = 1.5m, UnitPrice = 1 }, new() { ProductId = 9001, Quantity = 1, UnitPrice = 1 }],
        }));
        Assert.Equal(ErrorCodes.ValidationFailed, ex.Code);
        var fields = ex.Errors.Select(e => e.Field).ToList();
        Assert.Contains("supplierId", fields);
        Assert.Contains("lines[0].quantity", fields);   // PCS: whole numbers only
        Assert.Contains("lines[1].productId", fields);  // duplicate product
    }

    [Fact]
    public async Task List_tabs_filter_by_status()
    {
        var service = _kit.Po(FakeUser.Priya);
        var awaiting = await service.ListAsync(new PurchaseOrderFilter { Tab = PurchaseOrderTabs.AwaitingApproval }, new PageRequest(1, 100));
        var open = await service.ListAsync(new PurchaseOrderFilter { Tab = PurchaseOrderTabs.OpenForReceipt }, new PageRequest(1, 100, "-GrandTotal"));

        Assert.All(awaiting.Items, p => Assert.Equal(PurchaseOrderStatus.Submitted, p.Status));
        Assert.Equal(3, awaiting.TotalCount);
        Assert.All(open.Items, p => Assert.Contains(p.Status, new[] { PurchaseOrderStatus.Approved, PurchaseOrderStatus.PartiallyReceived }));
        Assert.Equal(open.Items.OrderByDescending(p => p.GrandTotal).Select(p => p.PoNumber), open.Items.Select(p => p.PoNumber));
    }

    [Fact]
    public async Task Cancel_is_refused_after_receipts_and_short_close_ends_the_order()
    {
        var id = _kit.PoId("PO-2026-00127");
        var marcus = _kit.Po(FakeUser.Marcus);
        var po = await marcus.GetAsync(id);
        Assert.DoesNotContain(DocumentActions.Cancel, po.AllowedActions);
        var ex = await Assert.ThrowsAnyAsync<DomainException>(() => marcus.CancelAsync(id, "No longer needed", po.RowVersion));
        Assert.Equal(ErrorCodes.InvalidTransition, ex.Code);

        var closed = await _kit.Po(FakeUser.Priya).CloseAsync(id, "Supplier out of stock", po.RowVersion);
        Assert.Equal(PurchaseOrderStatus.Closed, closed.Status);
        Assert.Equal("Supplier out of stock", closed.CloseReason);
        Assert.DoesNotContain(DocumentActions.CreateReceipt, closed.AllowedActions);
    }

    [Fact]
    public async Task Receipt_template_lists_open_lines_and_posting_receives_stock_once()
    {
        var poId = _kit.PoId("PO-2026-00127");
        var tom = _kit.Grn(FakeUser.Tom);
        var template = await tom.GetNewAsync(poId);
        Assert.Equal(["SKU-2040", "SKU-2201", "SKU-4105"], template.Lines.Select(l => l.Sku)); // SKU-3310 is complete
        Assert.Equal(400, template.Lines[0].QuantityOutstanding);

        var main = _kit.Store.Catalog.Main.WarehouseId;
        var before = _kit.Store.OnHandOf(9004, main);
        var draft = await tom.CreateAsync(new GoodsReceiptSaveRequest
        {
            PurchaseOrderId = poId,
            SupplierDeliveryNote = "DN-1",
            Lines = template.Lines.Select(l => new GoodsReceiptLineRequest { PurchaseOrderLineId = l.PurchaseOrderLineId, Quantity = l.QuantityOutstanding }).ToList(),
        });
        Assert.Equal(PostedDocumentStatus.Draft, draft.Status);
        Assert.Contains(DocumentActions.Post, draft.AllowedActions);

        var key = Guid.NewGuid();
        var posted = await tom.PostAsync(draft.GoodsReceiptId, draft.RowVersion, key);
        var replay = await tom.PostAsync(draft.GoodsReceiptId, draft.RowVersion, key);

        Assert.Equal(PostedDocumentStatus.Posted, posted.Status);
        Assert.Equal(PurchaseOrderStatus.FullyReceived, posted.PurchaseOrderStatus);
        Assert.Equal(posted.RowVersion, replay.RowVersion);
        Assert.Equal(before + 400, _kit.Store.OnHandOf(9004, main));

        var mismatch = await Assert.ThrowsAsync<AppException>(() => tom.PostAsync(_kit.GrnId("GRN-2026-00402"), draft.RowVersion, key));
        Assert.Equal(ErrorCodes.IdempotencyMismatch, mismatch.Code);
    }

    [Fact]
    public async Task Over_receipt_is_refused_unless_within_tolerance()
    {
        var poId = _kit.PoId("PO-2026-00124");
        var line = (await _kit.Po(FakeUser.Tom).GetAsync(poId)).Lines[0]; // 1,500 ordered
        var request = new GoodsReceiptSaveRequest { PurchaseOrderId = poId, Lines = [new() { PurchaseOrderLineId = line.PurchaseOrderLineId, Quantity = 1600 }] };

        var ex = await Assert.ThrowsAsync<AppException>(() => _kit.Grn(FakeUser.Tom).CreateAsync(request));
        Assert.Equal(ErrorCodes.OverReceipt, ex.Code);
        Assert.Equal($"lines[{line.PurchaseOrderLineId}].quantity", ex.Errors[0].Field);

        var tolerant = new OrderMockTestKit(tolerance: 10m);
        var ok = await tolerant.Grn(FakeUser.Tom).CreateAsync(request);
        Assert.Equal(1600, ok.TotalQuantity);
        Assert.Equal(1650, ok.Lines.Single(l => l.PurchaseOrderLineId == line.PurchaseOrderLineId).MaxReceivableQuantity);
    }

    [Fact]
    public async Task Reverse_needs_reversal_permission_and_recalculates_the_order()
    {
        var grnId = _kit.GrnId("GRN-2026-00411");
        var receipt = await _kit.Grn(FakeUser.Tom).GetAsync(grnId);
        Assert.DoesNotContain(DocumentActions.Reverse, receipt.AllowedActions);
        var forbidden = await Assert.ThrowsAsync<AppException>(() => _kit.Grn(FakeUser.Tom).ReverseAsync(grnId, "Wrong", receipt.RowVersion, Guid.NewGuid()));
        Assert.Equal(ErrorCodes.Forbidden, forbidden.Code);

        var priya = _kit.Grn(FakeUser.Priya);
        Assert.Contains(DocumentActions.Reverse, (await priya.GetAsync(grnId)).AllowedActions);
        // 6,000 received but only 4,350 available (2,000 reserved) at Main Warehouse: BR-INV-04 refuses the reversal.
        var short_ = await Assert.ThrowsAsync<AppException>(() => priya.ReverseAsync(grnId, "Counted short", receipt.RowVersion, Guid.NewGuid()));
        Assert.Equal(ErrorCodes.InsufficientStock, short_.Code);

        _kit.Store.AddStock(9005, _kit.Store.Catalog.Main.WarehouseId, 4000);
        var reversed = await priya.ReverseAsync(grnId, "Counted short on arrival", receipt.RowVersion, Guid.NewGuid());
        Assert.Equal(PostedDocumentStatus.Reversed, reversed.Status);
        Assert.Equal(PurchaseOrderStatus.PartiallyReceived, reversed.PurchaseOrderStatus);
        var po = await _kit.Po(FakeUser.Priya).GetAsync(_kit.PoId("PO-2026-00127"));
        Assert.Equal(0, po.Lines.Single(l => l.Sku == "SKU-2201").QuantityReceived);
    }

    [Fact]
    public async Task Pdf_is_a_pdf()
    {
        var bytes = await _kit.Po(FakeUser.Marcus).GetPdfAsync(_kit.PoId("PO-2026-00127"));
        Assert.Equal("%PDF-", System.Text.Encoding.ASCII.GetString(bytes, 0, 5));
    }
}
