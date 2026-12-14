using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Dashboard;
using StockFlow.Application.Reports;
using StockFlow.IntegrationTests.Infrastructure;

namespace StockFlow.IntegrationTests.Admin;

/// <summary>Dashboard (S-07, M8-01) scope and figures; reports R01–R11 on known rows (M8-02/M8-03), R05 reconciliation, export.</summary>
[Collection(WebCollection.Name)]
public class DashboardAndReportTests(StockFlowWebFactory factory)
{
    private async Task<(ReportTestData Data, IReadOnlyList<Dictionary<string, JsonElement>> Rows)> RunAsync(string code, string query = "", string user = Users.Inventory, bool byDestination = false)
    {
        var data = await ReportTestData.GetAsync(factory);
        var warehouse = byDestination ? data.Warehouse2Id : data.WarehouseId;
        var response = await factory.ClientFor(user).GetAsync($"/api/v1/reports/{code}?warehouseId={warehouse}{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.JsonAsync();
        var rows = body.GetProperty("data").GetProperty("rows").EnumerateArray()
            .Select(r => r.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone())).ToList();
        return (data, rows);
    }

    private static List<Dictionary<string, JsonElement>> Data(IEnumerable<Dictionary<string, JsonElement>> rows) =>
        rows.Where(r => r["rowKind"].GetString() == "data").ToList();

    private static decimal Num(Dictionary<string, JsonElement> row, string key) => row[key].GetDecimal();
    private static string? Str(Dictionary<string, JsonElement> row, string key) => row[key].ValueKind == JsonValueKind.Null ? null : row[key].ToString();

    private string Today(ReportTestData d) => $"&from={d.Today:yyyy-MM-dd}&to={d.Today:yyyy-MM-dd}";

    [Fact]
    public async Task Dashboard_figures_follow_the_warehouse_filter()
    {
        var d = await ReportTestData.GetAsync(factory);
        await using var scope = await factory.ScopeForAsync(Users.Inventory);
        var dash = await scope.ServiceProvider.GetRequiredService<IDashboardService>().GetAsync(d.WarehouseId);

        Assert.Equal(462.50m, dash.StockValue);          // 105 × 2.50 + 20 × 10
        Assert.Equal(1, dash.LowStockCount);             // A: available 95 < 200
        Assert.Equal(1, dash.ActiveWarehouses);
        Assert.Equal(1, dash.PurchaseOrdersOpenForReceipt);
        Assert.Equal(1, dash.SalesOrdersAwaitingDispatch);
        Assert.Equal(0, dash.TransfersInTransit);
        Assert.Equal(d.WarehouseName, Assert.Single(dash.StockByWarehouse!).Name);
        var recent = dash.RecentMovements!;
        Assert.Equal(6, recent.Count);
        Assert.Equal("Transfer out", recent[0].TypeLabel);
        Assert.Equal(d.TransferNumber, recent[0].DocumentNumber);
        Assert.Equal($"/goods-receipts/", recent.Single(m => m.DocumentNumber == d.GrnNumber).DocumentRoute![..16]);
        Assert.Equal(-10, recent[0].Quantity);
    }

    [Fact]
    public async Task Dashboard_follows_scope_and_hides_tiles_without_permission()
    {
        var d = await ReportTestData.GetAsync(factory);
        var warehouseUser = factory.ClientFor(Users.Warehouse); // MAIN only
        Assert.Equal(HttpStatusCode.NotFound, (await warehouseUser.GetAsync($"/api/v1/dashboard?warehouseId={d.WarehouseId}")).StatusCode);

        await using (var scope = await factory.ScopeForAsync(Users.Warehouse))
        {
            var dash = await scope.ServiceProvider.GetRequiredService<IDashboardService>().GetAsync(null);
            Assert.DoesNotContain(dash.StockByWarehouse!, w => w.WarehouseId == d.WarehouseId || w.WarehouseId == d.Warehouse2Id);
            Assert.DoesNotContain(dash.RecentMovements!, m => m.WarehouseName == d.WarehouseName);
            Assert.Equal(1, dash.ActiveWarehouses);
        }
        await using (var scope = await factory.ScopeForAsync(Users.Inventory))
        {
            var all = await scope.ServiceProvider.GetRequiredService<IDashboardService>().GetAsync(null);
            Assert.Contains(all.StockByWarehouse!, w => w.WarehouseId == d.WarehouseId);
        }
        await using (var scope = await factory.ScopeForAsync(Users.Purchasing))
        {
            var dash = await scope.ServiceProvider.GetRequiredService<IDashboardService>().GetAsync(null);
            Assert.Null(dash.SalesOrdersAwaitingDispatch); // no SalesOrders.View
            Assert.NotNull(dash.PurchaseOrdersAwaitingApproval);
        }
        await using (var scope = await factory.ScopeForAsync(Users.Admin))
        {
            var dash = await scope.ServiceProvider.GetRequiredService<IDashboardService>().GetAsync(null);
            Assert.NotNull(dash.AdjustmentsAwaitingApproval); // System Administrator has Inventory.View
            Assert.NotNull(dash.StockValue);
        }
    }

    [Fact]
    public async Task R01_stock_on_hand()
    {
        var (d, rows) = await RunAsync("R01");
        var a = Data(rows).Single(r => Str(r, "sku") == d.SkuA);
        Assert.Equal(105, Num(a, "onHand"));
        Assert.Equal(10, Num(a, "reserved"));
        Assert.Equal(95, Num(a, "available"));
        Assert.Equal(200, Num(a, "minimum"));
        Assert.Equal(2, Data(rows).Count);
    }

    [Fact]
    public async Task R02_valuation_has_subtotals_and_grand_total()
    {
        var (d, rows) = await RunAsync("R02");
        Assert.Equal(262.50m, Num(Data(rows).Single(r => Str(r, "sku") == d.SkuA), "value"));
        Assert.Equal(200m, Num(Data(rows).Single(r => Str(r, "sku") == d.SkuB), "value"));
        Assert.Equal(3, rows.Count(r => r["rowKind"].GetString() == "subtotal")); // two categories + the warehouse
        Assert.Equal(462.50m, Num(rows.Single(r => r["rowKind"].GetString() == "total"), "value"));

        var (_, filtered) = await RunAsync("R02", $"&categoryId={d.CategoryId}"); // parent includes its sub-category
        Assert.Equal(2, Data(filtered).Count);
    }

    [Fact]
    public async Task R03_low_stock_with_open_PO_quantity()
    {
        var (d, rows) = await RunAsync("R03");
        var a = Assert.Single(Data(rows));
        Assert.Equal(d.SkuA, Str(a, "sku"));
        Assert.Equal(105, Num(a, "shortfall"));
        Assert.Equal(10, Num(a, "openPoQuantity"));
    }

    [Fact]
    public async Task R04_ledger_lists_movements_in_order_with_balance_after()
    {
        var (d, rows) = await RunAsync("R04", Today(await ReportTestData.GetAsync(factory)));
        var list = Data(rows);
        Assert.Equal([d.GrnNumber, d.DispatchNumber, d.AdjustmentNumber, d.TransferNumber], list.Select(r => Str(r, "document")));
        Assert.Equal(50, Num(list[0], "in"));
        Assert.Equal(30, Num(list[1], "out"));
        Assert.Equal(105, Num(list[3], "balanceAfter"));

        var (_, opening) = await RunAsync("R04", $"&transactionType=OpeningStock&from={d.Today.AddDays(-7):yyyy-MM-dd}");
        Assert.Equal(2, Data(opening).Count);
    }

    [Fact]
    public async Task R05_movement_summary_reconciles_opening_movements_and_closing_with_the_balance()
    {
        var (d, rows) = await RunAsync("R05", Today(await ReportTestData.GetAsync(factory)));
        var a = Data(rows).Single(r => Str(r, "sku") == d.SkuA);
        Assert.Equal(100, Num(a, "opening"));     // ledger sum before the start date
        Assert.Equal(50, Num(a, "purchasesIn"));
        Assert.Equal(30, Num(a, "dispatchesOut"));
        Assert.Equal(10, Num(a, "transfersOut"));
        Assert.Equal(5, Num(a, "adjustmentsOut"));
        Assert.Equal(105, Num(a, "closing"));

        await using var scope = await factory.ScopeForAsync(Users.Inventory);
        var balances = (await factory.Db(scope).InventoryBalances.Where(b => b.WarehouseId == d.WarehouseId)
            .Select(b => new { b.Product!.Sku, b.QuantityOnHand }).ToListAsync()).ToDictionary(b => b.Sku, b => b.QuantityOnHand);
        foreach (var row in Data(rows))
        {
            var closing = Num(row, "opening") + Num(row, "purchasesIn") + Num(row, "transfersIn") + Num(row, "adjustmentsIn")
                          - Num(row, "dispatchesOut") - Num(row, "transfersOut") - Num(row, "adjustmentsOut");
            Assert.Equal(closing, Num(row, "closing"));
            Assert.Equal(balances[Str(row, "sku")!], Num(row, "closing"));
        }
    }

    [Fact]
    public async Task R06_adjustments_and_transfer_variances()
    {
        var (d, rows) = await RunAsync("R06", Today(await ReportTestData.GetAsync(factory)));
        var adj = Assert.Single(Data(rows));
        Assert.Equal(d.AdjustmentNumber, Str(adj, "number"));
        Assert.Equal(-5, Num(adj, "change"));
        Assert.Equal(-12.50m, Num(adj, "value"));

        var (_, destination) = await RunAsync("R06", Today(d), byDestination: true);
        var variance = Assert.Single(Data(destination));
        Assert.Equal(d.TransferNumber, Str(variance, "number"));
        Assert.Equal(-2, Num(variance, "change"));
        Assert.StartsWith("Transfer variance", Str(variance, "reason"));
    }

    [Fact]
    public async Task R07_transfers_show_quantities_and_variance()
    {
        var (d, rows) = await RunAsync("R07", Today(await ReportTestData.GetAsync(factory)));
        var t = Assert.Single(Data(rows));
        Assert.Equal(d.TransferNumber, Str(t, "number"));
        Assert.Equal("Variance Review", Str(t, "status"));
        Assert.Equal(8, Num(t, "receivedQuantity"));
        Assert.Equal(2, Num(t, "variance"));
    }

    [Fact]
    public async Task R08_to_R11_purchase_and_sales_documents()
    {
        var d = await ReportTestData.GetAsync(factory);
        var po = Assert.Single(Data((await RunAsync("R08", Today(d))).Rows));
        Assert.Equal(d.PoNumber, Str(po, "number"));
        Assert.Equal(83.3m, Num(po, "percentReceived"));
        Assert.Equal(150m, Num(po, "grandTotal"));

        var grn = Assert.Single(Data((await RunAsync("R09", Today(d))).Rows));
        Assert.Equal(d.GrnNumber, Str(grn, "grnNumber"));
        Assert.Equal(125m, Num(grn, "value"));

        var so = Assert.Single(Data((await RunAsync("R10", Today(d))).Rows));
        Assert.Equal(d.SoNumber, Str(so, "number"));
        Assert.Equal(30, Num(so, "dispatchedQuantity"));

        var (_, dispatches) = await RunAsync("R11", Today(d));
        var dsp = Assert.Single(Data(dispatches));
        Assert.Equal(d.DispatchNumber, Str(dsp, "dispatchNumber"));
        Assert.Equal(75m, Num(dsp, "costValue"));
        Assert.Equal(75m, Num(dispatches.Single(r => r["rowKind"].GetString() == "total"), "costValue"));
    }

    [Fact]
    public async Task Reports_follow_warehouse_scope()
    {
        var d = await ReportTestData.GetAsync(factory);
        Assert.Equal(HttpStatusCode.NotFound, (await factory.ClientFor(Users.Warehouse).GetAsync($"/api/v1/reports/R01?warehouseId={d.WarehouseId}")).StatusCode);
        var all = await (await factory.ClientFor(Users.Warehouse).GetAsync("/api/v1/reports/R01")).JsonAsync();
        Assert.DoesNotContain(all.GetProperty("data").GetProperty("rows").EnumerateArray(), r => r.GetProperty("warehouse").GetString() == d.WarehouseName);
    }

    [Fact]
    public async Task Export_writes_csv_and_xlsx_and_R12_runs_for_OpeningStock_holders_only()
    {
        var d = await ReportTestData.GetAsync(factory);
        var csv = await factory.ClientFor(Users.Viewer).GetAsync($"/api/v1/reports/R01?format=csv&warehouseId={d.WarehouseId}");
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        var text = await csv.Content.ReadAsStringAsync();
        Assert.StartsWith("SKU,Product,Warehouse", text.TrimStart('﻿'));
        Assert.Contains(d.SkuA, text);
        var xlsx = await factory.ClientFor(Users.Inventory).GetAsync($"/api/v1/reports/R02?format=xlsx&warehouseId={d.WarehouseId}");
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", xlsx.Content.Headers.ContentType!.MediaType);

        var inventoryCatalog = await (await factory.ClientFor(Users.Inventory).GetAsync("/api/v1/reports")).JsonAsync();
        var r12 = inventoryCatalog.GetProperty("data").EnumerateArray().Single(r => r.GetProperty("code").GetString() == "R12");
        Assert.True(r12.GetProperty("available").GetBoolean());
        Assert.Equal(12, inventoryCatalog.GetProperty("data").EnumerateArray().Count(r => r.GetProperty("available").GetBoolean()));
        var r12Run = await factory.ClientFor(Users.Inventory).GetAsync($"/api/v1/reports/R12?warehouseId={d.WarehouseId}&differencesOnly=true");
        Assert.Equal(HttpStatusCode.OK, r12Run.StatusCode);
        Assert.Equal(0, (await r12Run.JsonAsync()).GetProperty("data").GetProperty("totalRowCount").GetInt32()); // no differences

        var viewerCatalog = await (await factory.ClientFor(Users.Viewer).GetAsync("/api/v1/reports")).JsonAsync();
        Assert.DoesNotContain(viewerCatalog.GetProperty("data").EnumerateArray(), r => r.GetProperty("code").GetString() == "R12");
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientFor(Users.Viewer).GetAsync("/api/v1/reports/R12")).StatusCode);
    }

    [Fact]
    public async Task Export_refuses_more_than_100000_rows()
    {
        var error = Assert.Throws<StockFlow.Application.Common.AppException>(() => TabularExport.EnsureWithinCap(TabularExport.MaxExportRows + 1));
        Assert.Equal("export", error.Errors.Single().Field);
        TabularExport.EnsureWithinCap(TabularExport.MaxExportRows);
        await Task.CompletedTask;
    }
}
