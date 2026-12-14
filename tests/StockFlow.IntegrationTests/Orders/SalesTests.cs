using StockFlow.Application.Sales.Contracts;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Workflows;
using StockFlow.IntegrationTests.Infrastructure;
using static StockFlow.IntegrationTests.Orders.OrderTestKit;

namespace StockFlow.IntegrationTests.Orders;

/// <summary>Sales orders and dispatches through the real services (M7; BR-SAL-*, AT-02, AT-03).</summary>
[Collection(OrdersCollection.Name)]
public class SalesTests(StockFlowWebFactory factory)
{
    private readonly OrderTestKit kit = new(factory);

    [Fact]
    public async Task Shipping_address_is_copied_from_the_customer_and_editable_in_draft()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        var so = await kit.DraftSoAsync(main, (product, 2m));

        Assert.Equal("12 Dock Road", so.ShippingAddress.AddressLine1);
        Assert.Equal("Portsmouth", so.ShippingAddress.City);
        Assert.Matches(@"^SO-\d{4}-\d{5}$", so.SoNumber);
        Assert.Contains(DocumentActions.Confirm, so.AllowedActions);
        Assert.NotNull(so.Lines[0].Available); // Draft + Inventory.View

        var edited = await kit.So(Users.Sales, s => s.UpdateAsync(so.SalesOrderId, new SalesOrderSaveRequest
        {
            CustomerId = so.CustomerId, WarehouseId = main, RowVersion = so.RowVersion,
            ShippingAddress = new ShippingAddressDto { AddressLine1 = "Gate 4", City = "Southampton", Country = "UK" },
            Lines = [new() { SalesOrderLineId = so.Lines[0].SalesOrderLineId, ProductId = product, Quantity = 3, UnitPrice = 20, TaxRatePercent = 0 }],
        }));
        Assert.Equal("Gate 4", edited.ShippingAddress.AddressLine1);
        Assert.Equal(60m, edited.GrandTotal);
    }

    [Fact]
    public async Task AT_03_confirm_reserves_all_lines_or_none_and_names_every_short_line()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var (a, b) = (await kit.ProductAsync(), await kit.ProductAsync());
        await kit.StockAsync(main, a, 4m);
        await kit.StockAsync(main, b, 4m);
        var so = await kit.DraftSoAsync(main, (a, 3m), (b, 6m));

        var ex = await FailsAsync(() => kit.So(Users.Sales, s => s.ConfirmAsync(so.SalesOrderId, so.RowVersion)), ErrorCodes.InsufficientStock);

        var shortLine = Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<InsufficientStockLine>>(ex.Details));
        Assert.Equal(so.Lines[1].SalesOrderLineId, shortLine.LineId);
        Assert.Equal(4m, shortLine.Available);
        Assert.Equal(6m, shortLine.Requested);
        Assert.Contains(ex.Errors, e => e.Field == $"lines[{so.Lines[1].SalesOrderLineId}].quantity");
        Assert.Equal((4m, 0m), await kit.BalanceAsync(a, main)); // nothing reserved
        var after = await kit.So(Users.Sales, s => s.GetAsync(so.SalesOrderId));
        Assert.Equal(SalesOrderStatus.Draft, after.Status);
        Assert.All(after.Lines, l => Assert.Equal(0m, l.QuantityReserved));
    }

    [Fact]
    public async Task AT_02_dispatch_consumes_the_reservation_at_average_cost()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        await kit.StockAsync(main, product, 10m, price: 2.5m);
        var so = await kit.ConfirmedSoAsync(main, (product, 8m));
        Assert.Equal(SalesOrderStatus.Confirmed, so.Status);
        Assert.Equal(8m, so.Lines[0].QuantityReserved);
        Assert.Equal((10m, 8m), await kit.BalanceAsync(product, main));
        Assert.Contains(DocumentActions.CreateDispatch, (await kit.So(Users.Inventory, s => s.GetAsync(so.SalesOrderId))).AllowedActions);

        var template = await kit.Dsp(Users.Warehouse, s => s.GetNewAsync(so.SalesOrderId));
        Assert.Equal(8m, template.Lines[0].QuantityReservedRemaining);
        var over = await FailsAsync(() => kit.DraftDispatchAsync(so, (so.Lines[0].SalesOrderLineId, 9m)), ErrorCodes.ValidationFailed);
        Assert.Contains(over.Errors, e => e.Field == $"lines[{so.Lines[0].SalesOrderLineId}].quantity");

        var dispatch = await kit.DispatchAsync(so, (so.Lines[0].SalesOrderLineId, 5m));

        Assert.Equal(PostedDocumentStatus.Posted, dispatch.Status);
        Assert.Equal(SalesOrderStatus.PartiallyDispatched, dispatch.SalesOrderStatus);
        Assert.Equal(2.5m, dispatch.Lines[0].UnitCost); // BR-SAL-10 (Inventory Manager sees cost)
        Assert.Equal((5m, 3m), await kit.BalanceAsync(product, main));
        var reread = await kit.So(Users.Sales, s => s.GetAsync(so.SalesOrderId));
        Assert.Equal(3m, reread.Lines[0].QuantityReserved);
        Assert.Equal(5m, reread.Lines[0].QuantityDispatched);
        Assert.Null((await kit.Dsp(Users.Sales, s => s.GetAsync(dispatch.SalesDispatchId))).Lines[0].UnitCost); // no cost for sales

        var rest = await kit.DispatchAsync(reread, (so.Lines[0].SalesOrderLineId, 3m));
        Assert.Equal(SalesOrderStatus.FullyDispatched, rest.SalesOrderStatus);
        Assert.Equal((2m, 0m), await kit.BalanceAsync(product, main));
    }

    [Fact]
    public async Task BR_SAL_07_cancel_releases_every_reservation_and_is_refused_after_a_dispatch()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        await kit.StockAsync(main, product, 10m);
        var so = await kit.ConfirmedSoAsync(main, (product, 6m));

        var cancelled = await kit.So(Users.Sales, s => s.CancelAsync(so.SalesOrderId, "Customer withdrew", so.RowVersion));

        Assert.Equal(SalesOrderStatus.Cancelled, cancelled.Status);
        Assert.Equal(0m, cancelled.Lines[0].QuantityReserved);
        Assert.Equal((10m, 0m), await kit.BalanceAsync(product, main));

        var dispatched = await kit.ConfirmedSoAsync(main, (product, 4m));
        await kit.DispatchAsync(dispatched, (dispatched.Lines[0].SalesOrderLineId, 1m));
        var partial = await kit.So(Users.Sales, s => s.GetAsync(dispatched.SalesOrderId));
        Assert.DoesNotContain(DocumentActions.Cancel, partial.AllowedActions);
        await FailsAsync(() => kit.So(Users.Sales, s => s.CancelAsync(partial.SalesOrderId, "Too late", partial.RowVersion)), ErrorCodes.InvalidTransition);
    }

    [Fact]
    public async Task BR_SAL_08_short_close_releases_the_remaining_reservation()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        await kit.StockAsync(main, product, 10m);
        var so = await kit.ConfirmedSoAsync(main, (product, 8m));
        await FailsAsync(() => kit.So(Users.Sales, s => s.CloseAsync(so.SalesOrderId, "Early", so.RowVersion)), ErrorCodes.InvalidTransition);
        await kit.DispatchAsync(so, (so.Lines[0].SalesOrderLineId, 5m));
        var partial = await kit.So(Users.Sales, s => s.GetAsync(so.SalesOrderId));

        var closed = await kit.So(Users.Sales, s => s.CloseAsync(so.SalesOrderId, "Rest not needed", partial.RowVersion));

        Assert.Equal(SalesOrderStatus.Closed, closed.Status);
        Assert.Equal(0m, closed.Lines[0].QuantityReserved);
        Assert.Equal((5m, 0m), await kit.BalanceAsync(product, main));
        Assert.DoesNotContain(DocumentActions.CreateDispatch, closed.AllowedActions);
        await FailsAsync(() => kit.Dsp(Users.Inventory, s => s.GetNewAsync(so.SalesOrderId)), ErrorCodes.InvalidTransition);
    }

    [Fact]
    public async Task BR_SAL_09_dispatch_reversal_restores_stock_and_reservation_but_not_after_close()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        await kit.StockAsync(main, product, 10m);
        var so = await kit.ConfirmedSoAsync(main, (product, 8m));
        var dispatch = await kit.DispatchAsync(so, (so.Lines[0].SalesOrderLineId, 5m));

        await FailsAsync(() => kit.Dsp(Users.Warehouse, s => s.ReverseAsync(dispatch.SalesDispatchId, "x", dispatch.RowVersion, Guid.NewGuid())), ErrorCodes.Forbidden);
        var reversed = await kit.Dsp(Users.Inventory, s => s.ReverseAsync(dispatch.SalesDispatchId, "Wrong items picked", dispatch.RowVersion, Guid.NewGuid()));

        Assert.Equal(PostedDocumentStatus.Reversed, reversed.Status);
        Assert.Equal(SalesOrderStatus.Confirmed, reversed.SalesOrderStatus);
        Assert.Equal((10m, 8m), await kit.BalanceAsync(product, main));
        var reread = await kit.So(Users.Sales, s => s.GetAsync(so.SalesOrderId));
        Assert.Equal(8m, reread.Lines[0].QuantityReserved);
        Assert.Equal(0m, reread.Lines[0].QuantityDispatched);

        // Closed order: no reversal.
        var second = await kit.DispatchAsync(reread, (so.Lines[0].SalesOrderLineId, 2m));
        var partial = await kit.So(Users.Sales, s => s.GetAsync(so.SalesOrderId));
        await kit.So(Users.Sales, s => s.CloseAsync(so.SalesOrderId, "Done", partial.RowVersion));
        var posted = await kit.Dsp(Users.Inventory, s => s.GetAsync(second.SalesDispatchId));
        Assert.DoesNotContain(DocumentActions.Reverse, posted.AllowedActions);
        await FailsAsync(() => kit.Dsp(Users.Inventory, s => s.ReverseAsync(second.SalesDispatchId, "x", posted.RowVersion, Guid.NewGuid())), ErrorCodes.InvalidTransition);
    }

    [Fact]
    public async Task Dispatch_post_is_idempotent_and_a_second_post_is_already_posted()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        await kit.StockAsync(main, product, 5m);
        var so = await kit.ConfirmedSoAsync(main, (product, 5m));
        var draft = await kit.DraftDispatchAsync(so, (so.Lines[0].SalesOrderLineId, 2m));
        var key = Guid.NewGuid();

        var first = await kit.Dsp(Users.Inventory, s => s.PostAsync(draft.SalesDispatchId, draft.RowVersion, key));
        var replay = await kit.Dsp(Users.Inventory, s => s.PostAsync(draft.SalesDispatchId, draft.RowVersion, key));
        await FailsAsync(() => kit.Dsp(Users.Inventory, s => s.PostAsync(draft.SalesDispatchId, draft.RowVersion, Guid.NewGuid())), ErrorCodes.AlreadyPosted);

        Assert.Equal(first.StockPostingId, replay.StockPostingId);
        Assert.Equal((3m, 3m), await kit.BalanceAsync(product, main));
    }

    [Fact]
    public async Task Sales_order_out_of_scope_is_not_found_and_lists_are_scoped()
    {
        var north = await kit.WarehouseIdAsync("NORTH");
        var product = await kit.ProductAsync();
        var customer = await kit.CustomerAsync();
        // The Sales Manager (MAIN, SOUTH) can't create in NORTH, so the order is arranged through the DbContext.
        int id;
        await using (var scope = await factory.ScopeForAsync(Users.Inventory))
        {
            var db = factory.Db(scope);
            var so = new Domain.Sales.SalesOrder
            {
                SoNumber = "SX" + Unique(12), CustomerId = customer, WarehouseId = north, OrderDate = DateOnly.FromDateTime(DateTime.UtcNow),
                Items = [new Domain.Sales.SalesOrderItem { LineNumber = 1, ProductId = product, QuantityOrdered = 1, UnitPrice = 1 }],
            };
            db.SalesOrders.Add(so);
            await db.SaveChangesAsync();
            id = so.SalesOrderId;
        }

        await FailsAsync(() => kit.So(Users.Sales, s => s.GetAsync(id)), ErrorCodes.NotFound);
        Assert.Empty((await kit.So(Users.Sales, s => s.ListAsync(new SalesOrderFilter { CustomerId = customer }, new()))).Items);
        Assert.Single((await kit.So(Users.Inventory, s => s.ListAsync(new SalesOrderFilter { CustomerId = customer }, new()))).Items);
    }
}
