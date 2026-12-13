using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Common;
using StockFlow.Application.Inventory;
using StockFlow.Application.Transfers;
using StockFlow.Application.Transfers.Contracts;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Inventory;
using StockFlow.IntegrationTests.Infrastructure;
using static StockFlow.IntegrationTests.StockDocs.StockDocsKit;

namespace StockFlow.IntegrationTests.StockDocs;

/// <summary>Stock transfers through the real service on SQL Server (BR-TRF-01..08, AT-08, scope, self-approval).</summary>
[Collection(StockDocsCollection.Name)]
public class StockTransferServiceTests(StockFlowWebFactory factory)
{
    private readonly StockDocsKit _kit = new(factory);

    private Task<int> Main() => _kit.Data.WarehouseIdAsync("MAIN");
    private Task<int> North() => _kit.Data.WarehouseIdAsync("NORTH");
    private Task<int> South() => _kit.Data.WarehouseIdAsync("SOUTH");

    private static TransferDispatchRequest DispatchAll(TransferDto t, decimal? quantity = null) =>
        new(t.Lines.Select(l => new TransferDispatchLine(l.StockTransferItemId, quantity ?? l.QuantityRequested)).ToList(), t.RowVersion);

    private static TransferReceiveRequest Receive(TransferDto t, decimal quantity, string? reason = null) =>
        new(t.Lines.Select(l => new TransferReceiveLine(l.StockTransferItemId, quantity, reason)).ToList(), t.RowVersion);

    private async Task<decimal> InTransitListedAsync(int productId)
    {
        await using var scope = await factory.ScopeForAsync(Users.Inventory);
        var rows = await scope.ServiceProvider.GetRequiredService<IInventoryQueryService>()
            .ListInTransitAsync(new InTransitFilter { ProductId = productId }, new PageRequest(1, 100));
        return rows.Items.Sum(r => r.QuantityDispatched);
    }

    [Fact]
    public async Task AT_08_transfer_of_10_dispatched_then_8_received_goes_to_variance_review_and_is_acknowledged()
    {
        var main = await Main();
        var north = await North();
        var productId = await _kit.Data.CreateProductAsync();
        await _kit.OpeningStockAsync(productId, main, 20, 3m);
        var approved = await _kit.ApprovedTransferAsync(main, north, productId, 10);
        Assert.Equal(TransferStatus.Approved, approved.Status);
        Assert.Contains(TransferActions.Print, approved.AllowedActions);
        Assert.Equal(20m, await _kit.OnHandAsync(productId, main)); // approval reserves nothing (BR-TRF-03)

        var inTransit = await _kit.Transfers(Users.Warehouse, s => s.DispatchAsync(approved.StockTransferId, DispatchAll(approved), Guid.NewGuid()));

        Assert.Equal(TransferStatus.InTransit, inTransit.Status);
        Assert.Equal(10m, await _kit.OnHandAsync(productId, main));       // source −10 at dispatch
        Assert.Equal(0m, await _kit.OnHandAsync(productId, north));
        Assert.Equal(10m, await _kit.InTransitAsync(productId));          // in transit 10
        Assert.Equal(10m, await InTransitListedAsync(productId));         // /inventory/in-transit reads the same
        Assert.Equal(3m, inTransit.Lines.Single().UnitCost);
        Assert.Contains(TransferActions.Receive, (await _kit.Transfers(Users.Warehouse2, s => s.GetAsync(approved.StockTransferId))).AllowedActions);

        var received = await _kit.Transfers(Users.Warehouse2, s => s.ReceiveAsync(inTransit.StockTransferId, Receive(inTransit, 8, "Two broken in transit"), Guid.NewGuid()));

        Assert.Equal(TransferStatus.VarianceReview, received.Status);
        Assert.Equal(8m, await _kit.OnHandAsync(productId, north));       // destination +8
        Assert.Equal(10m, await _kit.OnHandAsync(productId, main));
        Assert.Equal(0m, await _kit.InTransitAsync(productId));           // in transit 0
        Assert.Equal(0m, await InTransitListedAsync(productId));
        var line = received.Lines.Single();
        Assert.Equal(2m, line.Variance);
        Assert.Equal("Two broken in transit", line.VarianceReason);
        Assert.True(received.HasVariance);
        var transferIn = (await _kit.Data.LedgerAsync(productId)).Single(t => t.TransactionType == TransactionType.TransferIn);
        Assert.Equal(3m, transferIn.UnitCost);
        Assert.Equal(8m, transferIn.Quantity);

        Assert.Equal(ErrorCodes.Forbidden, await CodeOf(() =>
            _kit.Transfers(Users.Warehouse2, s => s.AcknowledgeVarianceAsync(received.StockTransferId, "ok", received.RowVersion))));
        var done = await _kit.Transfers(Users.Inventory, s => s.AcknowledgeVarianceAsync(received.StockTransferId, "Accepted", received.RowVersion));

        Assert.Equal(TransferStatus.Received, done.Status);
        Assert.NotEqual(done.ReceivedByName, done.VarianceAcknowledgedByName);
        Assert.True(done.HasVariance);
        Assert.Equal(8m, await _kit.OnHandAsync(productId, north)); // no stock change on acknowledgement
        Assert.Equal(2, (await _kit.Data.LedgerAsync(productId)).Count(t => t.SourceId == approved.StockTransferId));
    }

    [Fact]
    public async Task BR_TRF_07_the_receiver_cannot_acknowledge_the_variance()
    {
        var main = await Main();
        var north = await North();
        var productId = await _kit.Data.CreateProductAsync();
        await _kit.OpeningStockAsync(productId, main, 10, 1m);
        var approved = await _kit.ApprovedTransferAsync(main, north, productId, 4);
        var inTransit = await _kit.Transfers(Users.Warehouse, s => s.DispatchAsync(approved.StockTransferId, DispatchAll(approved), Guid.NewGuid()));
        var received = await _kit.Transfers(Users.Inventory, s => s.ReceiveAsync(inTransit.StockTransferId, Receive(inTransit, 3, "lost"), Guid.NewGuid()));

        Assert.DoesNotContain(TransferActions.AcknowledgeVariance, received.AllowedActions);
        Assert.Equal(ErrorCodes.SelfApproval, await CodeOf(() =>
            _kit.Transfers(Users.Inventory, s => s.AcknowledgeVarianceAsync(received.StockTransferId, null, received.RowVersion))));
    }

    [Fact]
    public async Task BR_TRF_06_full_receipt_goes_straight_to_Received_and_a_short_line_needs_a_reason()
    {
        var main = await Main();
        var north = await North();
        var productId = await _kit.Data.CreateProductAsync();
        await _kit.OpeningStockAsync(productId, main, 10, 1m);
        var approved = await _kit.ApprovedTransferAsync(main, north, productId, 5);
        var inTransit = await _kit.Transfers(Users.Warehouse, s => s.DispatchAsync(approved.StockTransferId, DispatchAll(approved), Guid.NewGuid()));

        var noReason = await ErrorOf(() => _kit.Transfers(Users.Warehouse2, s => s.ReceiveAsync(inTransit.StockTransferId, Receive(inTransit, 4), Guid.NewGuid())));
        Assert.Contains(noReason.Errors, e => e.Field == $"lines[{inTransit.Lines[0].StockTransferItemId}].varianceReason");
        var tooMany = await ErrorOf(() => _kit.Transfers(Users.Warehouse2, s => s.ReceiveAsync(inTransit.StockTransferId, Receive(inTransit, 6), Guid.NewGuid())));
        Assert.Contains(tooMany.Errors, e => e.Field == $"lines[{inTransit.Lines[0].StockTransferItemId}].quantityReceived"); // BR-TRF-05: ≤ dispatched

        var received = await _kit.Transfers(Users.Warehouse2, s => s.ReceiveAsync(inTransit.StockTransferId, Receive(inTransit, 5), Guid.NewGuid()));
        Assert.Equal(TransferStatus.Received, received.Status);
        Assert.False(received.HasVariance);
        Assert.Equal(5m, await _kit.OnHandAsync(productId, north));
    }

    [Fact]
    public async Task BR_TRF_05_receive_needs_the_destination_in_scope()
    {
        var main = await Main();
        var north = await North();
        var productId = await _kit.Data.CreateProductAsync();
        await _kit.OpeningStockAsync(productId, main, 10, 1m);
        var approved = await _kit.ApprovedTransferAsync(main, north, productId, 5);
        var inTransit = await _kit.Transfers(Users.Warehouse, s => s.DispatchAsync(approved.StockTransferId, DispatchAll(approved), Guid.NewGuid()));

        Assert.DoesNotContain(TransferActions.Receive, inTransit.AllowedActions); // Tom sees it (source) but cannot receive
        Assert.Equal(ErrorCodes.NotFound, await CodeOf(() =>
            _kit.Transfers(Users.Warehouse, s => s.ReceiveAsync(inTransit.StockTransferId, Receive(inTransit, 5), Guid.NewGuid()))));
        Assert.Equal(TransferStatus.InTransit, (await _kit.Transfers(Users.Inventory, s => s.GetAsync(inTransit.StockTransferId))).Status);
    }

    [Fact]
    public async Task BR_TRF_04_dispatch_above_available_is_rejected_and_partial_dispatch_drops_the_remainder()
    {
        var main = await Main();
        var north = await North();
        var productId = await _kit.Data.CreateProductAsync();
        await _kit.OpeningStockAsync(productId, main, 6, 2m);
        var approved = await _kit.ApprovedTransferAsync(main, north, productId, 10);

        var shortError = await ErrorOf(() => _kit.Transfers(Users.Warehouse, s => s.DispatchAsync(approved.StockTransferId, DispatchAll(approved), Guid.NewGuid())));
        Assert.Equal(ErrorCodes.InsufficientStock, shortError.Code);
        var shortLine = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<InsufficientStockLine>>(shortError.Details));
        Assert.Equal(approved.Lines[0].StockTransferItemId, shortLine.LineId);
        Assert.Equal(6m, shortLine.Available);
        var overRequested = await ErrorOf(() => _kit.Transfers(Users.Warehouse, s => s.DispatchAsync(approved.StockTransferId, DispatchAll(approved, 11), Guid.NewGuid())));
        Assert.Equal(ErrorCodes.ValidationFailed, overRequested.Code);
        Assert.Equal(ErrorCodes.ValidationFailed, await CodeOf(() =>
            _kit.Transfers(Users.Warehouse, s => s.DispatchAsync(approved.StockTransferId, DispatchAll(approved, 0), Guid.NewGuid()))));
        Assert.Equal(ErrorCodes.NotFound, await CodeOf(() => // Lena (NORTH) cannot dispatch from MAIN
            _kit.Transfers(Users.Warehouse2, s => s.DispatchAsync(approved.StockTransferId, DispatchAll(approved, 6), Guid.NewGuid()))));

        var dispatched = await _kit.Transfers(Users.Warehouse, s => s.DispatchAsync(approved.StockTransferId, DispatchAll(approved, 6), Guid.NewGuid()));
        var line = dispatched.Lines.Single();
        Assert.Equal(6m, line.QuantityDispatched);
        Assert.Equal(4m, line.QuantityDropped);
        Assert.Equal(2m, line.UnitCost);
        Assert.Equal(0m, await _kit.OnHandAsync(productId, main));
        var transferOut = (await _kit.Data.LedgerAsync(productId)).Single(t => t.TransactionType == TransactionType.TransferOut);
        Assert.Equal(-6m, transferOut.Quantity);
        Assert.Equal(2m, (await _kit.Data.ProductAsync(productId)).AverageCost); // transfers do not change the average
    }

    [Fact]
    public async Task Dispatch_is_idempotent_with_the_same_key()
    {
        var main = await Main();
        var north = await North();
        var productId = await _kit.Data.CreateProductAsync();
        await _kit.OpeningStockAsync(productId, main, 10, 1m);
        var approved = await _kit.ApprovedTransferAsync(main, north, productId, 4);
        var key = Guid.NewGuid();

        var first = await _kit.Transfers(Users.Warehouse, s => s.DispatchAsync(approved.StockTransferId, DispatchAll(approved), key));
        var replay = await _kit.Transfers(Users.Warehouse, s => s.DispatchAsync(approved.StockTransferId, DispatchAll(approved), key));

        Assert.Equal(first.RowVersion, replay.RowVersion);
        Assert.Equal(6m, await _kit.OnHandAsync(productId, main));
    }

    [Fact]
    public async Task BR_TRF_01_source_differs_from_destination_both_active_and_source_in_scope()
    {
        var main = await Main();
        var north = await North();
        var productId = await _kit.Data.CreateProductAsync();

        var same = await ErrorOf(() => _kit.Transfers(Users.Warehouse, s => s.CreateAsync(new TransferSaveRequest
        {
            SourceWarehouseId = main, DestinationWarehouseId = main, Lines = [new TransferLineRequest(productId, 1)],
        })));
        Assert.Contains(same.Errors, e => e.Field == "destinationWarehouseId");
        Assert.Equal(ErrorCodes.NotFound, await CodeOf(() => _kit.Transfers(Users.Warehouse, s => s.CreateAsync(new TransferSaveRequest
        {
            SourceWarehouseId = north, DestinationWarehouseId = main, Lines = [new TransferLineRequest(productId, 1)],
        }))));

        var inactive = await _kit.Data.CreateWarehouseAsync();
        await _kit.Data.QueryAsync(async db =>
        {
            var w = await db.Warehouses.SingleAsync(x => x.WarehouseId == inactive);
            w.IsActive = false;
            return await db.SaveChangesAsync();
        });
        Assert.Equal(ErrorCodes.InactiveReference, await CodeOf(() => _kit.Transfers(Users.Warehouse, s => s.CreateAsync(new TransferSaveRequest
        {
            SourceWarehouseId = main, DestinationWarehouseId = inactive, Lines = [new TransferLineRequest(productId, 1)],
        }))));
        var destinations = await _kit.Transfers(Users.Warehouse, s => s.GetDestinationWarehousesAsync());
        Assert.Contains(destinations, w => w.WarehouseId == north); // not limited to scope
        Assert.DoesNotContain(destinations, w => w.WarehouseId == inactive);
    }

    [Fact]
    public async Task BR_TRF_02_one_line_per_product_quantity_above_zero_editable_only_in_Draft()
    {
        var main = await Main();
        var north = await North();
        var productId = await _kit.Data.CreateProductAsync();

        var invalid = await ErrorOf(() => _kit.Transfers(Users.Warehouse, s => s.CreateAsync(new TransferSaveRequest
        {
            SourceWarehouseId = main, DestinationWarehouseId = north, Lines = [new TransferLineRequest(productId, 1), new TransferLineRequest(productId, 0)],
        })));
        Assert.Contains(invalid.Errors, e => e.Field == "lines[1].productId");
        Assert.Contains(invalid.Errors, e => e.Field == "lines[1].quantityRequested");

        var draft = await _kit.Transfers(Users.Warehouse, s => s.CreateAsync(new TransferSaveRequest
        {
            SourceWarehouseId = main, DestinationWarehouseId = north, Lines = [new TransferLineRequest(productId, 2)],
        }));
        Assert.StartsWith("TRF-", draft.TransferNumber);
        var edited = await _kit.Transfers(Users.Warehouse, s => s.UpdateAsync(draft.StockTransferId, new TransferSaveRequest
        {
            SourceWarehouseId = main, DestinationWarehouseId = north, Lines = [new TransferLineRequest(productId, 3)], RowVersion = draft.RowVersion,
        }));
        Assert.Equal(3m, edited.Lines.Single().QuantityRequested);
        var submitted = await _kit.Transfers(Users.Warehouse, s => s.SubmitAsync(edited.StockTransferId, edited.RowVersion));
        Assert.Equal(ErrorCodes.InvalidTransition, await CodeOf(() => _kit.Transfers(Users.Warehouse, s => s.UpdateAsync(draft.StockTransferId, new TransferSaveRequest
        {
            SourceWarehouseId = main, DestinationWarehouseId = north, Lines = [new TransferLineRequest(productId, 4)], RowVersion = submitted.RowVersion,
        }))));
    }

    [Fact]
    public async Task BR_TRF_03_requester_cannot_approve_and_rejection_returns_to_Draft_with_reason()
    {
        var main = await Main();
        var north = await North();
        var productId = await _kit.Data.CreateProductAsync();
        var draft = await _kit.Transfers(Users.Inventory, s => s.CreateAsync(new TransferSaveRequest
        {
            SourceWarehouseId = main, DestinationWarehouseId = north, Lines = [new TransferLineRequest(productId, 2)],
        }));
        var submitted = await _kit.Transfers(Users.Inventory, s => s.SubmitAsync(draft.StockTransferId, draft.RowVersion));

        Assert.DoesNotContain(TransferActions.Approve, submitted.AllowedActions);
        Assert.Equal(ErrorCodes.SelfApproval, await CodeOf(() => _kit.Transfers(Users.Inventory, s => s.ApproveAsync(submitted.StockTransferId, submitted.RowVersion))));
        Assert.Equal(ErrorCodes.Forbidden, await CodeOf(() => _kit.Transfers(Users.Warehouse, s => s.ApproveAsync(submitted.StockTransferId, submitted.RowVersion))));

        var byTom = await _kit.Transfers(Users.Warehouse, s => s.CreateAsync(new TransferSaveRequest
        {
            SourceWarehouseId = main, DestinationWarehouseId = north, Lines = [new TransferLineRequest(productId, 2)],
        }));
        var tomSubmitted = await _kit.Transfers(Users.Warehouse, s => s.SubmitAsync(byTom.StockTransferId, byTom.RowVersion));
        Assert.Equal(ErrorCodes.ValidationFailed, await CodeOf(() => _kit.Transfers(Users.Inventory, s => s.RejectAsync(tomSubmitted.StockTransferId, " ", tomSubmitted.RowVersion))));
        var rejected = await _kit.Transfers(Users.Inventory, s => s.RejectAsync(tomSubmitted.StockTransferId, "Wrong destination", tomSubmitted.RowVersion));
        Assert.Equal(TransferStatus.Draft, rejected.Status);
        Assert.Equal("Wrong destination", rejected.RejectedReason);
        Assert.False(string.IsNullOrEmpty(rejected.RejectedByName));
    }

    [Fact]
    public async Task BR_TRF_08_cancel_only_before_dispatch()
    {
        var main = await Main();
        var north = await North();
        var productId = await _kit.Data.CreateProductAsync();
        await _kit.OpeningStockAsync(productId, main, 10, 1m);
        var approved = await _kit.ApprovedTransferAsync(main, north, productId, 2);
        var other = await _kit.ApprovedTransferAsync(main, north, productId, 1);

        Assert.Equal(ErrorCodes.ValidationFailed, await CodeOf(() => _kit.Transfers(Users.Warehouse, s => s.CancelAsync(other.StockTransferId, "", other.RowVersion))));
        var cancelled = await _kit.Transfers(Users.Warehouse, s => s.CancelAsync(other.StockTransferId, "No longer needed", other.RowVersion));
        Assert.Equal(TransferStatus.Cancelled, cancelled.Status);
        Assert.DoesNotContain(TransferActions.Print, cancelled.AllowedActions);

        var inTransit = await _kit.Transfers(Users.Warehouse, s => s.DispatchAsync(approved.StockTransferId, DispatchAll(approved), Guid.NewGuid()));
        Assert.DoesNotContain(TransferActions.Cancel, inTransit.AllowedActions);
        Assert.Equal(ErrorCodes.InvalidTransition, await CodeOf(() =>
            _kit.Transfers(Users.Warehouse, s => s.CancelAsync(inTransit.StockTransferId, "Too late", inTransit.RowVersion))));
    }

    [Fact]
    public async Task Scope_transfer_between_other_warehouses_is_not_found_and_not_listed()
    {
        var north = await North();
        var south = await South();
        var productId = await _kit.Data.CreateProductAsync();
        var draft = await _kit.Transfers(Users.Inventory, s => s.CreateAsync(new TransferSaveRequest
        {
            SourceWarehouseId = north, DestinationWarehouseId = south, Lines = [new TransferLineRequest(productId, 1)],
        }));

        Assert.Equal(ErrorCodes.NotFound, await CodeOf(() => _kit.Transfers(Users.Warehouse, s => s.GetAsync(draft.StockTransferId))));
        Assert.Equal(ErrorCodes.NotFound, await CodeOf(() => _kit.Transfers(Users.Warehouse, s => s.GetTransferNotePdfAsync(draft.StockTransferId))));
        Assert.Empty((await _kit.Transfers(Users.Warehouse, s => s.ListAsync(new TransferFilter(), new PageRequest(1, 100, search: draft.TransferNumber)))).Items);
        Assert.Single((await _kit.Transfers(Users.Warehouse2, s => s.ListAsync(new TransferFilter(), new PageRequest(1, 100, search: draft.TransferNumber)))).Items);
    }

    [Fact]
    public async Task Work_queues_and_audit_entries()
    {
        var main = await Main();
        var north = await North();
        var productId = await _kit.Data.CreateProductAsync();
        await _kit.OpeningStockAsync(productId, main, 10, 1m);
        var approved = await _kit.ApprovedTransferAsync(main, north, productId, 2);

        var toDispatch = await _kit.Transfers(Users.Warehouse, s => s.ListAsync(new TransferFilter { Tab = TransferListTab.ToDispatch }, new PageRequest(1, 100, search: approved.TransferNumber)));
        Assert.Single(toDispatch.Items);
        Assert.Empty((await _kit.Transfers(Users.Warehouse2, s => s.ListAsync(new TransferFilter { Tab = TransferListTab.ToDispatch }, new PageRequest(1, 100, search: approved.TransferNumber)))).Items);
        var inTransit = await _kit.Transfers(Users.Warehouse, s => s.DispatchAsync(approved.StockTransferId, DispatchAll(approved), Guid.NewGuid()));
        Assert.Single((await _kit.Transfers(Users.Warehouse2, s => s.ListAsync(new TransferFilter { Tab = TransferListTab.InTransit }, new PageRequest(1, 100, search: approved.TransferNumber)))).Items);

        var pdf = await _kit.Transfers(Users.Warehouse2, s => s.GetTransferNotePdfAsync(inTransit.StockTransferId));
        Assert.Equal("application/pdf", pdf.ContentType);
        Assert.Equal($"{inTransit.TransferNumber}.pdf", pdf.FileName);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf.Content, 0, 4));

        var actions = await _kit.Data.QueryAsync(db => db.AuditLogs
            .Where(a => a.EntityType == StockTransferService.EntityType && a.EntityId == approved.StockTransferId.ToString())
            .Select(a => a.Action).ToListAsync());
        Assert.Equal([AuditActions.Approve, AuditActions.Create, AuditActions.Dispatch, AuditActions.Submit], actions.Order().ToList());
    }
}
