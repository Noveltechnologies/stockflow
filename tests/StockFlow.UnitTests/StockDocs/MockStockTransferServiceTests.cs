using System.Text;
using StockFlow.Application.Common;
using StockFlow.Application.Transfers.Contracts;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Web.Mocks.StockDocs;
using static StockFlow.UnitTests.StockDocs.MockStockDocsFixture;
using P = StockFlow.Web.Mocks.StockDocs.MockStockDocsSampleData;

namespace StockFlow.UnitTests.StockDocs;

/// <summary>The in-memory transfer service behaves like BR-TRF-01..08 / 02-workflows.</summary>
public class MockStockTransferServiceTests
{
    private readonly MockStockDocsStore _store = NewStore();

    private static TransferLineRequest L(int product, decimal quantity) => new(product, quantity);

    private static TransferSaveRequest Request(int source, int destination, params TransferLineRequest[] lines) =>
        new() { SourceWarehouseId = source, DestinationWarehouseId = destination, Lines = lines };

    [Fact]
    public async Task Sample_data_covers_every_status()
    {
        var page = await Transfers(_store, Priya).ListAsync(new TransferFilter(), new PageRequest(1, 100));
        Assert.True(page.TotalCount >= 10);
        Assert.All(Enum.GetValues<TransferStatus>(), s => Assert.Contains(page.Items, i => i.Status == s));
    }

    [Fact]
    public async Task Full_lifecycle_with_dropped_remainder_shortfall_and_variance_acknowledgement()
    {
        var tom = Transfers(_store, Tom);
        var draft = await tom.CreateAsync(Request(Main, North, L(P.PackingTape, 100), L(P.PalletWrap, 10)));
        Assert.Equal(TransferStatus.Draft, draft.Status);
        Assert.Equal(1350, draft.Lines[0].AvailableAtSource);
        var submitted = await tom.SubmitAsync(draft.StockTransferId, draft.RowVersion);
        Assert.Equal(TransferStatus.Submitted, submitted.Status);
        ThrowsCode(ErrorCodes.Forbidden, () => tom.ApproveAsync(draft.StockTransferId, submitted.RowVersion));

        var priya = Transfers(_store, Priya);
        var approved = await priya.ApproveAsync(draft.StockTransferId, submitted.RowVersion);
        Assert.Equal(TransferStatus.Approved, approved.Status);

        var forTom = await tom.GetAsync(draft.StockTransferId);
        Assert.Contains(TransferActions.Dispatch, forTom.AllowedActions);
        Assert.Contains(TransferActions.Print, forTom.AllowedActions);
        var lineTape = forTom.Lines[0].StockTransferItemId;
        var lineWrap = forTom.Lines[1].StockTransferItemId;
        var dispatched = await tom.DispatchAsync(draft.StockTransferId,
            new TransferDispatchRequest([new(lineTape, 80), new(lineWrap, 10)], forTom.RowVersion), Guid.NewGuid());
        Assert.Equal(TransferStatus.InTransit, dispatched.Status);
        Assert.Equal(20, dispatched.Lines[0].QuantityDropped);
        Assert.Equal(2.85m, dispatched.Lines[0].UnitCost);
        Assert.Equal(1370, _store.OnHand("MAIN", P.PackingTape));
        ThrowsCode(ErrorCodes.InvalidTransition, () => tom.CancelAsync(draft.StockTransferId, "Too late", dispatched.RowVersion));
        Assert.DoesNotContain(TransferActions.Receive, dispatched.AllowedActions); // Tom is not in North

        var lena = Transfers(_store, Lena);
        var forLena = await lena.GetAsync(draft.StockTransferId);
        Assert.Contains(TransferActions.Receive, forLena.AllowedActions);
        var noReason = Assert.ThrowsAny<DomainException>(() => lena.ReceiveAsync(draft.StockTransferId,
            new TransferReceiveRequest([new(lineTape, 76, null), new(lineWrap, 10, null)], forLena.RowVersion), Guid.NewGuid()).GetAwaiter().GetResult());
        Assert.Contains(noReason.Errors, e => e.Field == $"lines[{lineTape}].varianceReason");

        var received = await lena.ReceiveAsync(draft.StockTransferId,
            new TransferReceiveRequest([new(lineTape, 76, "4 rolls crushed"), new(lineWrap, 10, null)], forLena.RowVersion), Guid.NewGuid());
        Assert.Equal(TransferStatus.VarianceReview, received.Status);
        Assert.Equal(4, received.Lines[0].Variance);
        Assert.True(received.HasVariance);
        Assert.Equal(1196, _store.OnHand("NORTH", P.PackingTape));

        var forPriya = await priya.GetAsync(draft.StockTransferId);
        Assert.Contains(TransferActions.AcknowledgeVariance, forPriya.AllowedActions);
        var done = await priya.AcknowledgeVarianceAsync(draft.StockTransferId, "Carrier claim raised", forPriya.RowVersion);
        Assert.Equal(TransferStatus.Received, done.Status);
        Assert.Equal("Priya Nair", done.VarianceAcknowledgedByName);
    }

    [Fact]
    public async Task Receiver_cannot_acknowledge_own_variance()
    {
        var store = _store;
        var transfer = store.Transfers.Single(t => t.Id == 48);
        transfer.ReceivedBy = P.Priya;
        var priya = Transfers(store, Priya);
        var doc = await priya.GetAsync(48);
        Assert.DoesNotContain(TransferActions.AcknowledgeVariance, doc.AllowedActions);
        ThrowsCode(ErrorCodes.SelfApproval, () => priya.AcknowledgeVarianceAsync(48, null, doc.RowVersion));
    }

    [Fact]
    public async Task Requester_cannot_approve_own_transfer()
    {
        var store = _store;
        var priya = Transfers(store, Priya);
        var own = await priya.CreateAsync(Request(South, Main, L(P.Gloves, 10)));
        var submitted = await priya.SubmitAsync(own.StockTransferId, own.RowVersion);
        Assert.DoesNotContain(TransferActions.Approve, submitted.AllowedActions);
        ThrowsCode(ErrorCodes.SelfApproval, () => priya.ApproveAsync(own.StockTransferId, submitted.RowVersion));
        var sam = Transfers(store, Sam);
        var approved = await sam.ApproveAsync(own.StockTransferId, submitted.RowVersion);
        Assert.Equal(TransferStatus.Approved, approved.Status);
    }

    [Fact]
    public async Task Dispatch_is_limited_by_requested_and_available()
    {
        var priya = Transfers(_store, Priya);
        var doc = await priya.GetAsync(56); // SOUTH → MAIN: 2,400 hex nuts requested, 2,140 available
        var nuts = doc.Lines.Single(l => l.ProductId == P.HexNutM8);
        Assert.Equal(2140, nuts.AvailableAtSource);
        var gloves = doc.Lines.Single(l => l.ProductId == P.Gloves);

        ThrowsCode(ErrorCodes.InsufficientStock, () => priya.DispatchAsync(56,
            new TransferDispatchRequest([new(nuts.StockTransferItemId, 2400), new(gloves.StockTransferItemId, 60)], doc.RowVersion), Guid.NewGuid()));
        ThrowsCode(ErrorCodes.ValidationFailed, () => priya.DispatchAsync(56,
            new TransferDispatchRequest([new(nuts.StockTransferItemId, 2500)], doc.RowVersion), Guid.NewGuid()));
        ThrowsCode(ErrorCodes.ValidationFailed, () => priya.DispatchAsync(56,
            new TransferDispatchRequest([new(nuts.StockTransferItemId, 0), new(gloves.StockTransferItemId, 0)], doc.RowVersion), Guid.NewGuid()));

        var key = Guid.NewGuid();
        var request = new TransferDispatchRequest([new(nuts.StockTransferItemId, 2140), new(gloves.StockTransferItemId, 60)], doc.RowVersion);
        var dispatched = await priya.DispatchAsync(56, request, key);
        var replay = await priya.DispatchAsync(56, request, key);
        Assert.Same(dispatched, replay);
        Assert.Equal(0, _store.OnHand("SOUTH", P.HexNutM8));
        Assert.Equal(260, dispatched.Lines.Single(l => l.ProductId == P.HexNutM8).QuantityDropped);
    }

    [Fact]
    public async Task Receiving_everything_marks_the_transfer_received()
    {
        var tom = Transfers(_store, Tom);
        var doc = await tom.GetAsync(49); // NORTH → MAIN in transit, 57.5 L oil
        var line = Assert.Single(doc.Lines);
        ThrowsCode(ErrorCodes.ValidationFailed, () => tom.ReceiveAsync(49,
            new TransferReceiveRequest([new(line.StockTransferItemId, 58, null)], doc.RowVersion), Guid.NewGuid()));
        var received = await tom.ReceiveAsync(49, new TransferReceiveRequest([new(line.StockTransferItemId, 57.5m, null)], doc.RowVersion), Guid.NewGuid());
        Assert.Equal(TransferStatus.Received, received.Status);
        Assert.Equal(438m, _store.OnHand("MAIN", P.HydraulicOil));
    }

    [Fact]
    public async Task Scope_rules_for_requester_list_tabs_and_visibility()
    {
        var lena = Transfers(_store, Lena);
        ThrowsCode(ErrorCodes.NotFound, () => lena.GetAsync(47)); // MAIN → SOUTH
        ThrowsCode(ErrorCodes.NotFound, () => lena.CreateAsync(Request(Main, North, L(P.Gloves, 1))));
        var invalid = Assert.ThrowsAny<DomainException>(() => lena.CreateAsync(Request(North, North, L(P.Gloves, 1))).GetAwaiter().GetResult());
        Assert.Contains(invalid.Errors, e => e.Field == "destinationWarehouseId");

        var toReceive = await lena.ListAsync(new TransferFilter { Tab = TransferListTab.InTransit }, new PageRequest());
        Assert.Equal(["TRF-2026-00051"], toReceive.Items.Select(i => i.TransferNumber).ToArray());
        var tom = Transfers(_store, Tom);
        var toDispatch = await tom.ListAsync(new TransferFilter { Tab = TransferListTab.ToDispatch }, new PageRequest());
        Assert.Equal(["TRF-2026-00050"], toDispatch.Items.Select(i => i.TransferNumber).ToArray());
        var approvals = await Transfers(_store, Priya).ListAsync(new TransferFilter { Tab = TransferListTab.AwaitingApproval }, new PageRequest());
        Assert.Equal(2, approvals.TotalCount);

        var destinations = await lena.GetDestinationWarehousesAsync();
        Assert.Equal(3, destinations.Count); // any active warehouse, not only scope
    }

    [Fact]
    public async Task Cancel_needs_a_reason_and_only_before_dispatch()
    {
        var tom = Transfers(_store, Tom);
        var doc = await tom.GetAsync(50);
        ThrowsCode(ErrorCodes.ValidationFailed, () => tom.CancelAsync(50, "", doc.RowVersion));
        var cancelled = await tom.CancelAsync(50, "No longer needed", doc.RowVersion);
        Assert.Equal(TransferStatus.Cancelled, cancelled.Status);
        Assert.Equal("No longer needed", cancelled.CancelReason);
        Assert.DoesNotContain(TransferActions.Print, cancelled.AllowedActions);
    }

    [Fact]
    public async Task Transfer_note_is_a_pdf()
    {
        var file = await Transfers(_store, Lena).GetTransferNotePdfAsync(51);
        Assert.Equal("TRF-2026-00051.pdf", file.FileName);
        Assert.Equal("application/pdf", file.ContentType);
        var text = Encoding.Latin1.GetString(file.Content);
        Assert.StartsWith("%PDF-1.4", text);
        Assert.Contains("SKU-3310", text);
        Assert.EndsWith("%%EOF\n", text);
        ThrowsCode(ErrorCodes.InvalidTransition, () => Transfers(_store, Tom).GetTransferNotePdfAsync(54)); // Draft
    }
}
