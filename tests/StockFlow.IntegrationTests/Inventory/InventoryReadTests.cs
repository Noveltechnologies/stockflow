using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Common;
using StockFlow.Application.Identity;
using StockFlow.Application.Inventory;
using StockFlow.Application.Inventory.Posting;
using StockFlow.Application.Security;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Identity;
using StockFlow.IntegrationTests.Infrastructure;

namespace StockFlow.IntegrationTests.Inventory;

/// <summary>Inventory read side: services and /api/v1 endpoints, permission and warehouse scope (AT-14 style).</summary>
[Collection(InventoryCollection.Name)]
public class InventoryReadTests(StockFlowWebFactory factory)
{
    private readonly StockTestData _data = new(factory);

    private async Task<T> Query<T>(string userEmail, Func<IInventoryQueryService, Task<T>> query)
    {
        await using var scope = await factory.ScopeForAsync(userEmail);
        return await query(scope.ServiceProvider.GetRequiredService<IInventoryQueryService>());
    }

    [Fact]
    public async Task S19_balances_show_quantities_incoming_low_stock_value_and_totals()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var north = await _data.WarehouseIdAsync("NORTH");
        var products = await _data.CreateProductsAsync(2, minimumStock: 50);
        var category = (await _data.ProductAsync(products[0])).CategoryId;
        await _data.OpeningStockAsync(products[0], main, 100, 2m);
        await _data.OpeningStockAsync(products[0], north, 30, 2m);
        await _data.OpeningStockAsync(products[1], main, 10, 1m);
        await _data.AdjustAsync(products[1], main, -10); // zero stock row
        await _data.WithEngineAsync(e => e.ReserveAsync([new ReservationLine(products[0], north, 5)]));
        await _data.CreateTransferAsync(main, north, products[0], 20, 20, TransferStatus.InTransit);

        var filter = new StockBalanceFilter { CategoryId = category };
        var page = await Query(Users.Inventory, q => q.ListBalancesAsync(filter, new PageRequest(1, 25)));

        Assert.Equal(2, page.TotalCount); // zero row hidden by default
        var northRow = page.Items.Single(i => i.WarehouseId == north);
        Assert.Equal(30m, northRow.OnHand);
        Assert.Equal(5m, northRow.Reserved);
        Assert.Equal(25m, northRow.Available);
        Assert.Equal(20m, northRow.Incoming);
        Assert.True(northRow.IsLowStock);
        Assert.Equal(25m, northRow.Shortfall);
        Assert.Equal(60m, northRow.Value);
        Assert.False(page.Items.Single(i => i.WarehouseId == main).IsLowStock);

        var withZero = await Query(Users.Inventory, q => q.ListBalancesAsync(filter with { HideZero = false }, new PageRequest(1, 25)));
        Assert.Equal(3, withZero.TotalCount);

        var lowOnly = await Query(Users.Inventory, q => q.ListBalancesAsync(filter with { LowStockOnly = true, HideZero = false }, new PageRequest(1, 25)));
        Assert.Equal([north, main], lowOnly.Items.Select(i => i.WarehouseId!.Value).OrderByDescending(w => w == north).ToArray());

        var totals = await Query(Users.Inventory, q => q.GetBalanceTotalsAsync(filter));
        Assert.Equal(new StockBalanceTotalsDto(2, 130m, 5m, 125m, 20m, 260m), totals);

        var bySku = await Query(Users.Inventory, q => q.ListBalancesAsync(new StockBalanceFilter(), new PageRequest(1, 25, search: northRow.Sku)));
        Assert.All(bySku.Items, i => Assert.Equal(products[0], i.ProductId));
    }

    [Fact]
    public async Task S19_by_product_grouping_sums_warehouses_with_child_rows()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var south = await _data.WarehouseIdAsync("SOUTH");
        var productId = await _data.CreateProductAsync(minimumStock: 10);
        var category = (await _data.ProductAsync(productId)).CategoryId;
        await _data.OpeningStockAsync(productId, main, 40, 3m);
        await _data.OpeningStockAsync(productId, south, 4, 3m);

        var page = await Query(Users.Inventory, q => q.ListBalancesAsync(new StockBalanceFilter { CategoryId = category, GroupBy = StockGrouping.Product }, new PageRequest(1, 25)));
        var totals = await Query(Users.Inventory, q => q.GetBalanceTotalsAsync(new StockBalanceFilter { CategoryId = category, GroupBy = StockGrouping.Product }));

        var row = Assert.Single(page.Items);
        Assert.Null(row.WarehouseId);
        Assert.Equal(44m, row.OnHand);
        Assert.Equal(132m, row.Value);
        Assert.True(row.IsLowStock);
        Assert.Equal(6m, row.Shortfall);
        Assert.Equal(2, row.WarehouseCount);
        Assert.Equal(2, row.Warehouses!.Count);
        Assert.Equal(1, totals.Rows);
    }

    [Fact]
    public async Task AT_14_scoped_user_sees_only_assigned_warehouses_and_gets_404_outside()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var north = await _data.WarehouseIdAsync("NORTH");
        var productId = await _data.CreateProductAsync();
        var category = (await _data.ProductAsync(productId)).CategoryId;
        await _data.OpeningStockAsync(productId, main, 5, 1m);
        var northPosting = await _data.OpeningStockAsync(productId, north, 6, 1m);

        var visible = await Query(Users.Warehouse, q => q.ListBalancesAsync(new StockBalanceFilter { CategoryId = category }, new PageRequest(1, 25)));
        Assert.Equal([main], visible.Items.Select(i => i.WarehouseId!.Value).ToArray());

        var client = factory.ClientFor(Users.Warehouse);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/inventory/balances/{productId}/{north}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/inventory/balances?warehouseId={north}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/stock-transactions/{northPosting.Lines[0].StockTransactionId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/stock-transactions?warehouseId={north}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/inventory/balances/{productId}/{main}")).StatusCode);

        var ledger = await Query(Users.Warehouse, q => q.ListTransactionsAsync(new StockTransactionFilter { ProductId = productId }, new PageRequest(1, 25)));
        Assert.All(ledger.Items, t => Assert.Equal(main, t.WarehouseId));
    }

    [Fact]
    public async Task Inventory_View_is_required_for_every_read_endpoint()
    {
        var email = await CreateUserWithoutInventoryViewAsync();
        var client = factory.ClientFor(email);
        foreach (var url in new[] { "/api/v1/inventory/balances", "/api/v1/inventory/balances/totals", "/api/v1/inventory/balances/1/1",
                     "/api/v1/inventory/low-stock", "/api/v1/inventory/in-transit", "/api/v1/stock-transactions", "/api/v1/stock-transactions/1" })
        {
            var response = await client.GetAsync(url);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{url} → {response.StatusCode}");
            Assert.Equal("forbidden", (await response.JsonAsync()).ErrorCode());
        }

        await using var scope = await factory.ScopeForAsync(email);
        var service = scope.ServiceProvider.GetRequiredService<IInventoryQueryService>();
        var ex = await Assert.ThrowsAsync<AppException>(() => service.ListBalancesAsync(new StockBalanceFilter(), new PageRequest()));
        Assert.Equal("forbidden", ex.Code);
    }

    [Fact]
    public async Task Balances_endpoint_returns_list_envelope_and_detail()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        await _data.OpeningStockAsync(productId, main, 12, 1.5m);
        var sku = (await _data.ProductAsync(productId)).Sku;
        var client = factory.ClientFor(Users.Viewer);

        var list = await (await client.GetAsync($"/api/v1/inventory/balances?search={sku}&groupBy=Product")).JsonAsync();
        var detail = await (await client.GetAsync($"/api/v1/inventory/balances/{productId}/{main}")).JsonAsync();
        var totals = await (await client.GetAsync($"/api/v1/inventory/balances/totals?search={sku}")).JsonAsync();

        Assert.Equal(1, list.GetProperty("data").GetProperty("totalCount").GetInt32());
        Assert.Equal(12m, list.GetProperty("data").GetProperty("items")[0].GetProperty("onHand").GetDecimal());
        Assert.Equal(18m, detail.GetProperty("data").GetProperty("value").GetDecimal());
        Assert.Equal(12m, totals.GetProperty("data").GetProperty("onHand").GetDecimal());
    }

    [Fact]
    public async Task S21_low_stock_lists_shortfall_and_open_purchase_quantity()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync(minimumStock: 100);
        await _data.OpeningStockAsync(productId, main, 30, 1m);
        await _data.CreatePurchaseReceiptAsync(main, productId, ordered: 40, received: 0, unitPrice: 1m); // approved PO, nothing received

        var page = await Query(Users.Purchasing, q => q.ListLowStockAsync(new LowStockFilter { WarehouseId = main }, new PageRequest(1, 100)));
        var row = page.Items.Single(i => i.ProductId == productId);

        Assert.Equal(30m, row.Available);
        Assert.Equal(100m, row.MinimumStock);
        Assert.Equal(70m, row.Shortfall);
        Assert.Equal(40m, row.OpenPurchaseQuantity);
        var response = await factory.ClientFor(Users.Purchasing).GetAsync($"/api/v1/inventory/low-stock?warehouseId={main}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task S22_in_transit_lists_lines_with_days_and_flags_older_than_7_days()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var south = await _data.WarehouseIdAsync("SOUTH");
        var productId = await _data.CreateProductAsync();
        var old = await _data.CreateTransferAsync(main, south, productId, 10, 8, TransferStatus.InTransit, DateTime.UtcNow.AddDays(-10));
        var fresh = await _data.CreateTransferAsync(main, south, productId, 5, 5, TransferStatus.InTransit, DateTime.UtcNow.AddDays(-1));
        await _data.CreateTransferAsync(main, south, productId, 5, 0, TransferStatus.Approved);

        var page = await Query(Users.Inventory, q => q.ListInTransitAsync(new InTransitFilter { ProductId = productId }, new PageRequest(1, 25)));
        var overdue = await Query(Users.Inventory, q => q.ListInTransitAsync(new InTransitFilter { ProductId = productId, OverdueOnly = true }, new PageRequest(1, 25)));
        var bySalesUser = await Query(Users.Sales, q => q.ListInTransitAsync(new InTransitFilter { ProductId = productId }, new PageRequest(1, 25))); // SOUTH in scope
        var byNorthUser = await Query(Users.Warehouse2, q => q.ListInTransitAsync(new InTransitFilter { ProductId = productId }, new PageRequest(1, 25)));

        Assert.Equal(2, page.TotalCount);
        var oldRow = page.Items.Single(i => i.StockTransferId == old.StockTransferId);
        Assert.Equal(10, oldRow.DaysInTransit);
        Assert.True(oldRow.IsOverdue);
        Assert.Equal(8m, oldRow.QuantityDispatched);
        Assert.False(page.Items.Single(i => i.StockTransferId == fresh.StockTransferId).IsOverdue);
        Assert.Equal(old.StockTransferId, Assert.Single(overdue.Items).StockTransferId);
        Assert.Equal(2, bySalesUser.TotalCount);
        Assert.Equal(0, byNorthUser.TotalCount);

        var sorted = await Query(Users.Inventory, q => q.ListInTransitAsync(new InTransitFilter { ProductId = productId }, new PageRequest(1, 25, sort: "-daysInTransit")));
        Assert.Equal(old.StockTransferId, sorted.Items[0].StockTransferId);
    }

    [Fact]
    public async Task S20_ledger_lists_R04_columns_with_document_numbers_users_and_reversal_links()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        await _data.OpeningStockAsync(productId, main, 10, 2m);
        var adjustment = await _data.CreateAdjustmentAsync(main, AdjustmentReason.Damaged, productId);
        var decrease = await _data.PostAsync(StockTestData.AdjustmentRequest(adjustment, productId, main, -3));
        var reversal = await _data.WithEngineAsync(e => e.ReverseAsync(new ReversalRequest
        {
            SourceType = PostingSourceType.StockAdjustment, SourceId = adjustment.StockAdjustmentId, IdempotencyKey = Guid.NewGuid(),
        }));

        var page = await Query(Users.Viewer, q => q.ListTransactionsAsync(new StockTransactionFilter { ProductId = productId }, new PageRequest(1, 25)));

        Assert.Equal(3, page.TotalCount); // default range: this month
        var top = page.Items[0];
        Assert.Equal(reversal.Lines[0].StockTransactionId, top.StockTransactionId); // newest first
        Assert.True(top.IsReversal);
        Assert.Equal(decrease.Lines[0].StockTransactionId, top.ReversesTransactionId);
        Assert.Equal(adjustment.AdjustmentNumber, top.DocumentNumber);
        Assert.Equal(3m, top.QuantityIn);
        Assert.Equal(10m, top.BalanceAfter);
        Assert.NotNull(top.UserName);
        var decreaseRow = page.Items.Single(i => i.StockTransactionId == decrease.Lines[0].StockTransactionId);
        Assert.Equal(3m, decreaseRow.QuantityOut);
        Assert.Equal(TransactionType.AdjustmentDecrease, decreaseRow.TransactionType);

        var byType = await Query(Users.Viewer, q => q.ListTransactionsAsync(new StockTransactionFilter { ProductId = productId, TransactionType = TransactionType.OpeningStock }, new PageRequest(1, 25)));
        Assert.Equal(1, byType.TotalCount);
        var lastMonth = await Query(Users.Viewer, q => q.ListTransactionsAsync(new StockTransactionFilter
        {
            ProductId = productId, From = DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(-2)), To = DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(-1)),
        }, new PageRequest(1, 25)));
        Assert.Equal(0, lastMonth.TotalCount);
        var byDocument = await Query(Users.Viewer, q => q.ListTransactionsAsync(new StockTransactionFilter(), new PageRequest(1, 25, search: adjustment.AdjustmentNumber)));
        Assert.Equal(2, byDocument.TotalCount);

        var detail = await Query(Users.Viewer, q => q.GetTransactionAsync(decrease.Lines[0].StockTransactionId));
        Assert.Equal(reversal.Lines[0].StockTransactionId, detail.ReversedByTransactionId);
        Assert.Equal(adjustment.AdjustmentNumber, detail.DocumentNumber);
        var api = await factory.ClientFor(Users.Viewer).GetAsync($"/api/v1/stock-transactions?productId={productId}&transactionType=AdjustmentDecrease");
        Assert.Equal(2, (await api.JsonAsync()).GetProperty("data").GetProperty("totalCount").GetInt32()); // decrease + its reversal
    }

    [Fact]
    public async Task Product_stock_tab_and_open_orders_for_the_master_data_module()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var north = await _data.WarehouseIdAsync("NORTH");
        var productId = await _data.CreateProductAsync(minimumStock: 20);
        await _data.OpeningStockAsync(productId, main, 15, 4m);
        await _data.CreateTransferAsync(main, north, productId, 5, 5, TransferStatus.InTransit);
        await _data.CreatePurchaseReceiptAsync(main, productId, 30, 0, 4m);
        var (so, _) = await _data.CreateSalesDispatchAsync(main, productId, 7, 1);
        await _data.QueryAsync(db => db.SalesOrderItems.Where(i => i.SalesOrderId == so.SalesOrderId)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.QuantityReserved, 7m)));

        var stock = await Query(Users.Inventory, q => q.GetProductStockAsync(productId));
        var mainRow = stock.Warehouses.Single(w => w.WarehouseId == main);
        var northRow = stock.Warehouses.Single(w => w.WarehouseId == north);
        Assert.Equal(15m, mainRow.OnHand);
        Assert.True(mainRow.IsLowStock);
        Assert.Equal(5m, mainRow.Shortfall);
        Assert.Equal(5m, northRow.IncomingInTransit);
        Assert.False(northRow.HasBalance);
        Assert.Equal(60m, stock.TotalValue);

        var scoped = await Query(Users.Warehouse, q => q.GetProductStockAsync(productId));
        Assert.DoesNotContain(scoped.Warehouses, w => w.WarehouseId == north);

        var open = await Query(Users.Inventory, q => q.GetProductOpenOrdersAsync(productId));
        var mainOpen = open.Warehouses.Single(w => w.WarehouseId == main);
        Assert.Equal(30m, mainOpen.OpenPurchaseQuantity);
        Assert.Equal(7m, mainOpen.OpenSalesQuantity);
        Assert.Equal(7m, mainOpen.ReservedOnSalesOrders);
        Assert.Equal(5m, mainOpen.InTransitOutgoing);
        Assert.Equal(5m, open.Warehouses.Single(w => w.WarehouseId == north).InTransitIncoming);

        var ledger = await Query(Users.Inventory, q => q.ListProductLedgerAsync(productId, null, new PageRequest(1, 25)));
        Assert.Equal(1, ledger.TotalCount);
    }

    [Fact]
    public async Task R12_reconciliation_requires_OpeningStock_permission_and_shows_no_difference()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        await _data.OpeningStockAsync(productId, main, 9, 1m);
        var sku = (await _data.ProductAsync(productId)).Sku;

        var forbidden = await factory.ClientFor(Users.Warehouse).GetAsync("/api/v1/inventory/reconciliation");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        var ok = await (await factory.ClientFor(Users.Inventory).GetAsync($"/api/v1/inventory/reconciliation?search={sku}")).JsonAsync();
        var row = ok.GetProperty("data").GetProperty("items")[0];
        Assert.Equal(9m, row.GetProperty("balanceOnHand").GetDecimal());
        Assert.Equal(9m, row.GetProperty("ledgerSum").GetDecimal());
        Assert.Equal(0m, row.GetProperty("difference").GetDecimal());

        var summary = await (await factory.ClientFor(Users.Inventory).GetAsync("/api/v1/inventory/reconciliation/summary")).JsonAsync();
        Assert.Equal(0, summary.GetProperty("data").GetProperty("differences").GetInt32());
    }

    [Fact]
    public async Task M4_08_nightly_job_reports_clean_ledger_and_alerts_on_a_difference()
    {
        var main = await _data.WarehouseIdAsync("MAIN");
        var productId = await _data.CreateProductAsync();
        await _data.OpeningStockAsync(productId, main, 4, 1m);

        // A tampered balance (bypassing the engine) must be detected and audited.
        await _data.QueryAsync(db => db.Database.ExecuteSqlAsync(
            $"UPDATE [inventory].[InventoryBalance] SET [QuantityOnHand] = 5 WHERE [ProductId] = {productId}"));
        try
        {
            await using var scope = await factory.ScopeForAsync(null);
            var result = await scope.ServiceProvider.GetRequiredService<IReconciliationJobService>().RunAsync();
            var diff = Assert.Single(result.LedgerDifferences, d => d.ProductId == productId);
            Assert.Equal(1m, diff.Difference);
            Assert.False(result.IsClean);
            Assert.True(await _data.QueryAsync(db => db.AuditLogs.AnyAsync(a => a.Action == InventoryAuditActions.Reconcile && a.OccurredAt >= result.RanAtUtc)));
        }
        finally
        {
            await _data.QueryAsync(db => db.Database.ExecuteSqlAsync(
                $"UPDATE [inventory].[InventoryBalance] SET [QuantityOnHand] = 4 WHERE [ProductId] = {productId}"));
        }
    }

    private async Task<string> CreateUserWithoutInventoryViewAsync()
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var role = new ApplicationRole { Name = "No inventory " + StockTestData.Unique(), Description = "Test role without Inventory.View" };
        Assert.True((await roles.CreateAsync(role)).Succeeded);
        var db = factory.Db(scope);
        db.RolePermissions.Add(new RolePermission { RoleId = role.Id, Permission = Permissions.DashboardView });
        await db.SaveChangesAsync();
        var email = $"noinv-{StockTestData.Unique()}@test.local".ToLowerInvariant();
        var user = new ApplicationUser { UserName = email, Email = email, FullName = "No Inventory", EmailConfirmed = true };
        Assert.True((await users.CreateAsync(user, "Password!2026x")).Succeeded);
        Assert.True((await users.AddToRoleAsync(user, role.Name!)).Succeeded);
        return email;
    }
}
