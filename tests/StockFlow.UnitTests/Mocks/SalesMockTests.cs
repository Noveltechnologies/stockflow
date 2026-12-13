using StockFlow.Application.Common;
using StockFlow.Application.Purchasing.Contracts;
using StockFlow.Application.Sales.Contracts;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Workflows;

namespace StockFlow.UnitTests.Mocks;

/// <summary>Sales mocks: reserve all-or-nothing at confirmation, dispatch within the reservation, reversal restores (BR-SAL).</summary>
public class SalesMockTests
{
    private readonly OrderMockTestKit _kit = new();

    private int North => _kit.Store.Catalog.North.WarehouseId;

    [Fact]
    public void Seed_covers_every_status_and_matches_the_mockup_availability()
    {
        Assert.Equal(20, _kit.Store.SalesOrders.Count);
        Assert.Equal(Enum.GetValues<SalesOrderStatus>().ToHashSet(), _kit.Store.SalesOrders.Select(s => s.Status).ToHashSet());
        Assert.Equal(Enum.GetValues<PostedDocumentStatus>().ToHashSet(), _kit.Store.Dispatches.Select(d => d.Status).ToHashSet());
        Assert.Equal(980, _kit.Store.Available(9004, North));   // SKU-2040
        Assert.Equal(2080, _kit.Store.Available(9001, North));  // SKU-1001
        Assert.Equal(132, _kit.Store.Available(9009, North));   // SKU-5002
    }

    [Fact]
    public async Task Confirm_with_a_short_line_reserves_nothing_and_lists_the_line()
    {
        var aisha = _kit.So(FakeUser.Aisha);
        // SO-2026-00244 is at North Depot: Aisha (MAIN, SOUTH) cannot see it; the Inventory Manager confirms here.
        var priya = new FakeUser(Web.Mocks.MockUsers.Priya, "Priya Nair", StockFlow.Application.Security.Roles.InventoryManager,
            [StockFlow.Application.Security.Permissions.SalesOrdersConfirm, StockFlow.Application.Security.Permissions.SalesOrdersCreate]);
        var service = _kit.So(priya);
        var id = _kit.SoId("SO-2026-00244");
        var so = await service.GetAsync(id);
        Assert.Equal(4213.31m, so.GrandTotal);
        Assert.Equal(132, so.Lines.Single(l => l.Sku == "SKU-5002").Available);
        await Assert.ThrowsAsync<AppException>(() => aisha.GetAsync(id));

        var ex = await Assert.ThrowsAsync<AppException>(() => service.ConfirmAsync(id, so.RowVersion));
        Assert.Equal(ErrorCodes.InsufficientStock, ex.Code);
        var line = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<InsufficientStockLine>>(ex.Details));
        Assert.Equal(("SKU-5002", 132m, 150m), (line.Sku, line.Available, line.Requested));
        Assert.Equal(so.Lines.Single(l => l.Sku == "SKU-5002").SalesOrderLineId, line.LineId);
        Assert.Equal(SalesOrderStatus.Draft, (await service.GetAsync(id)).Status);
        Assert.Equal(132, _kit.Store.Available(9009, North));

        var fixedQty = await service.UpdateAsync(id, new SalesOrderSaveRequest
        {
            CustomerId = so.CustomerId, WarehouseId = so.WarehouseId, ShippingAddress = so.ShippingAddress,
            Lines = so.Lines.Select(l => new SalesOrderLineRequest
            {
                SalesOrderLineId = l.SalesOrderLineId, ProductId = l.ProductId, Quantity = l.Sku == "SKU-5002" ? 132 : l.QuantityOrdered,
                UnitPrice = l.UnitPrice, DiscountPercent = l.DiscountPercent, TaxRatePercent = l.TaxRatePercent,
            }).ToList(),
            RowVersion = so.RowVersion,
        });
        var confirmed = await service.ConfirmAsync(id, fixedQty.RowVersion);
        Assert.Equal(SalesOrderStatus.Confirmed, confirmed.Status);
        Assert.All(confirmed.Lines, l => Assert.Equal(l.QuantityOrdered, l.QuantityReserved));
        Assert.Equal(0, _kit.Store.Available(9009, North));
        Assert.Equal("Unit 4, Quay Road", confirmed.ShippingAddress.AddressLine1);
    }

    [Fact]
    public async Task New_order_copies_the_customer_address_and_cancel_releases_reservations()
    {
        var aisha = _kit.So(FakeUser.Aisha);
        var main = _kit.Store.Catalog.Main.WarehouseId;
        var created = await aisha.CreateAsync(new SalesOrderSaveRequest
        {
            CustomerId = 9203, WarehouseId = main,
            Lines = [new() { ProductId = 9001, Quantity = 100, UnitPrice = 0.75m, TaxRatePercent = 15 }],
        });
        Assert.Equal("SO-2026-00245", created.SoNumber);
        Assert.Equal("Kestrel House", created.ShippingAddress.AddressLine1);
        Assert.Equal(new HashSet<string> { DocumentActions.Edit, DocumentActions.Delete, DocumentActions.Confirm, DocumentActions.Cancel },
            created.AllowedActions.ToHashSet());

        var before = _kit.Store.Available(9001, main);
        var confirmed = await aisha.ConfirmAsync(created.SalesOrderId, created.RowVersion);
        Assert.Equal(before - 100, _kit.Store.Available(9001, main));
        var cancelled = await aisha.CancelAsync(created.SalesOrderId, "Customer changed their mind", confirmed.RowVersion);
        Assert.Equal(SalesOrderStatus.Cancelled, cancelled.Status);
        Assert.Equal(before, _kit.Store.Available(9001, main));
    }

    [Fact]
    public async Task Dispatch_is_limited_to_the_reservation_and_reversal_restores_it()
    {
        var soId = _kit.SoId("SO-2026-00236"); // Confirmed at Main Warehouse
        var tom = _kit.Dsp(FakeUser.Tom);
        var template = await tom.GetNewAsync(soId);
        Assert.Equal([24m, 36m], template.Lines.Select(l => l.QuantityReservedRemaining));

        var tooMany = await Assert.ThrowsAsync<AppException>(() => tom.CreateAsync(new SalesDispatchSaveRequest
        {
            SalesOrderId = soId, Lines = [new() { SalesOrderLineId = template.Lines[0].SalesOrderLineId, Quantity = 25 }],
        }));
        Assert.Equal(ErrorCodes.ValidationFailed, tooMany.Code);
        Assert.Equal($"lines[{template.Lines[0].SalesOrderLineId}].quantity", tooMany.Errors[0].Field);

        var main = _kit.Store.Catalog.Main.WarehouseId;
        var onHand = _kit.Store.OnHandOf(9009, main);
        var draft = await tom.CreateAsync(new SalesDispatchSaveRequest
        {
            SalesOrderId = soId, CarrierReference = "UPS 1",
            Lines = [new() { SalesOrderLineId = template.Lines[0].SalesOrderLineId, Quantity = 24 }],
        });
        var posted = await tom.PostAsync(draft.SalesDispatchId, draft.RowVersion, Guid.NewGuid());
        Assert.Equal(SalesOrderStatus.PartiallyDispatched, posted.SalesOrderStatus);
        Assert.Equal(onHand - 24, _kit.Store.OnHandOf(9009, main));
        Assert.Null(posted.Lines[0].UnitCost); // Warehouse Manager may not see cost
        Assert.Contains(OrderDocumentActions.Print, posted.AllowedActions);

        var priya = _kit.Dsp(FakeUser.Priya);
        var asPriya = await priya.GetAsync(draft.SalesDispatchId);
        Assert.Equal(5.40m, asPriya.Lines[0].UnitCost);
        var reversed = await priya.ReverseAsync(draft.SalesDispatchId, "Returned unopened", asPriya.RowVersion, Guid.NewGuid());
        Assert.Equal(SalesOrderStatus.Confirmed, reversed.SalesOrderStatus);
        Assert.Equal(onHand, _kit.Store.OnHandOf(9009, main));
        Assert.Equal(24, (await _kit.So(FakeUser.Aisha).GetAsync(soId)).Lines[0].QuantityReserved);
    }

    [Fact]
    public async Task Short_close_releases_the_remaining_reservation()
    {
        var aisha = _kit.So(FakeUser.Aisha);
        var id = _kit.SoId("SO-2026-00235"); // Partially Dispatched, Main Warehouse
        var so = await aisha.GetAsync(id);
        Assert.Contains(DocumentActions.Close, so.AllowedActions);
        Assert.DoesNotContain(DocumentActions.Cancel, so.AllowedActions);

        var closed = await aisha.CloseAsync(id, "Customer cancelled the rest", so.RowVersion);
        Assert.Equal(SalesOrderStatus.Closed, closed.Status);
        Assert.All(closed.Lines, l => Assert.Equal(0, l.QuantityReserved));
    }

    [Fact]
    public async Task Awaiting_dispatch_tab_lists_confirmed_and_partially_dispatched()
    {
        var result = await _kit.So(FakeUser.Aisha).ListAsync(new SalesOrderFilter { Tab = SalesOrderTabs.AwaitingDispatch }, new PageRequest(1, 100));
        Assert.NotEmpty(result.Items);
        Assert.All(result.Items, s => Assert.Contains(s.Status, new[] { SalesOrderStatus.Confirmed, SalesOrderStatus.PartiallyDispatched }));
        Assert.All(result.Items, s => Assert.NotEqual("North Depot", s.WarehouseName));
    }
}
