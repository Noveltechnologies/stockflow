using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Purchasing;
using StockFlow.Application.Purchasing.Contracts;
using StockFlow.Application.Sales;
using StockFlow.Application.Sales.Contracts;
using StockFlow.IntegrationTests.Infrastructure;
using StockFlow.Web.Mocks;

namespace StockFlow.IntegrationTests.Orders;

/// <summary>/api/v1 purchasing and sales endpoints: envelopes, permissions, scope, Idempotency-Key, PDFs.</summary>
[Collection(OrdersCollection.Name)]
public class OrderApiTests(StockFlowWebFactory factory)
{
    private readonly OrderTestKit kit = new(factory);

    private static HttpRequestMessage Action(string url, object body, Guid? key = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        if (key is { } k) request.Headers.Add("Idempotency-Key", k.ToString());
        return request;
    }

    private static string B64(byte[] rowVersion) => Convert.ToBase64String(rowVersion);

    [Fact]
    public async Task Real_services_replace_the_mocks_even_with_UseMockServices_on()
    {
        Assert.False(factory.Services.GetRequiredService<MockServiceRegistry>().AnyActive);
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        Assert.IsType<PurchaseOrderService>(scope.ServiceProvider.GetRequiredService<IPurchaseOrderService>());
        Assert.IsType<GoodsReceiptService>(scope.ServiceProvider.GetRequiredService<IGoodsReceiptService>());
        Assert.IsType<SalesOrderService>(scope.ServiceProvider.GetRequiredService<ISalesOrderService>());
        Assert.IsType<SalesDispatchService>(scope.ServiceProvider.GetRequiredService<ISalesDispatchService>());
    }

    [Fact]
    public async Task Purchase_Manager_creates_with_201_and_Location_but_cannot_approve()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        var supplier = await kit.SupplierAsync();
        var client = factory.ClientFor(Users.Purchasing);

        var created = await client.PostAsJsonAsync("/api/v1/purchase-orders", new
        {
            supplierId = supplier, warehouseId = main,
            lines = new[] { new { productId = product, quantity = 2, unitPrice = 1_000_000m, discountPercent = 0, taxRatePercent = 0 } },
        });
        var body = await created.JsonAsync();

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.True(body.GetProperty("success").GetBoolean());
        var data = body.GetProperty("data");
        var id = data.GetProperty("purchaseOrderId").GetInt32();
        Assert.Equal($"/api/v1/purchase-orders/{id}", created.Headers.Location!.OriginalString);
        Assert.Equal("Draft", data.GetProperty("status").GetString());
        var rowVersion = data.GetProperty("rowVersion").GetString()!;

        var submitted = await (await client.SendAsync(Action($"/api/v1/purchase-orders/{id}/submit", new { rowVersion }))).JsonAsync();
        Assert.Equal("Submitted", submitted.GetProperty("data").GetProperty("status").GetString());
        rowVersion = submitted.GetProperty("data").GetProperty("rowVersion").GetString()!;

        var approve = await client.SendAsync(Action($"/api/v1/purchase-orders/{id}/approve", new { rowVersion }));
        Assert.Equal(HttpStatusCode.Forbidden, approve.StatusCode);
        Assert.Equal("forbidden", (await approve.JsonAsync()).ErrorCode());

        var approved = await factory.ClientFor(Users.Inventory).SendAsync(Action($"/api/v1/purchase-orders/{id}/approve", new { rowVersion }));
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal("Approved", (await approved.JsonAsync()).GetProperty("data").GetProperty("status").GetString());
    }

    [Fact]
    public async Task Validation_errors_use_the_error_envelope_with_line_fields()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync(allowsDecimal: false);
        var supplier = await kit.SupplierAsync();

        var response = await factory.ClientFor(Users.Purchasing).PostAsJsonAsync("/api/v1/purchase-orders", new
        {
            supplierId = supplier, warehouseId = main,
            lines = new[] { new { productId = product, quantity = 1.5m, unitPrice = -1m, discountPercent = 0, taxRatePercent = 0 } },
        });
        var body = await response.JsonAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(body.GetProperty("success").GetBoolean());
        Assert.Equal("validation_failed", body.ErrorCode());
        var fields = body.GetProperty("errors").EnumerateArray().Select(e => e.GetProperty("field").GetString()).ToList();
        Assert.Contains("lines[0].quantity", fields);
        Assert.Contains("lines[0].unitPrice", fields);
        Assert.True(body.TryGetProperty("traceId", out _));
    }

    [Fact]
    public async Task Sales_Manager_confirms_through_the_api_and_insufficient_stock_is_422()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        await kit.StockAsync(main, product, 5m);
        var ok = await kit.DraftSoAsync(main, (product, 5m));
        var tooMuch = await kit.DraftSoAsync(main, (product, 1m));
        var client = factory.ClientFor(Users.Sales);

        var confirmed = await client.SendAsync(Action($"/api/v1/sales-orders/{ok.SalesOrderId}/confirm", new { rowVersion = B64(ok.RowVersion) }));
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        Assert.Equal("Confirmed", (await confirmed.JsonAsync()).GetProperty("data").GetProperty("status").GetString());

        var refused = await client.SendAsync(Action($"/api/v1/sales-orders/{tooMuch.SalesOrderId}/confirm", new { rowVersion = B64(tooMuch.RowVersion) }));
        Assert.Equal((HttpStatusCode)422, refused.StatusCode);
        Assert.Equal("insufficient_stock", (await refused.JsonAsync()).ErrorCode());

        var forbidden = await factory.ClientFor(Users.Purchasing).SendAsync(Action($"/api/v1/sales-orders/{tooMuch.SalesOrderId}/confirm", new { rowVersion = B64(tooMuch.RowVersion) }));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    [Fact]
    public async Task Warehouse_Manager_posts_receipts_in_scope_only_and_needs_an_Idempotency_Key()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        var po = await kit.ApprovedPoAsync(main, (product, 10m, 1m));
        var draft = await kit.DraftReceiptAsync(po, Users.Warehouse, (po.Lines[0].PurchaseOrderLineId, 3m));
        var url = $"/api/v1/goods-receipts/{draft.GoodsReceiptId}/post";
        var body = new { rowVersion = B64(draft.RowVersion) };

        var noKey = await factory.ClientFor(Users.Warehouse).SendAsync(Action(url, body));
        Assert.Equal(HttpStatusCode.BadRequest, noKey.StatusCode);
        Assert.Equal("validation_failed", (await noKey.JsonAsync()).ErrorCode());

        var outOfScope = await factory.ClientFor(Users.Warehouse2).SendAsync(Action(url, body, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.NotFound, outOfScope.StatusCode);
        Assert.Equal("not_found", (await outOfScope.JsonAsync()).ErrorCode());

        var key = Guid.NewGuid();
        var posted = await factory.ClientFor(Users.Warehouse).SendAsync(Action(url, body, key));
        Assert.Equal(HttpStatusCode.OK, posted.StatusCode);
        var data = (await posted.JsonAsync()).GetProperty("data");
        Assert.Equal("Posted", data.GetProperty("status").GetString());

        var replay = await factory.ClientFor(Users.Warehouse).SendAsync(Action(url, body, key));
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(data.GetProperty("stockPostingId").GetInt32(), (await replay.JsonAsync()).GetProperty("data").GetProperty("stockPostingId").GetInt32());

        var again = await factory.ClientFor(Users.Warehouse).SendAsync(Action(url, body, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("already_posted", (await again.JsonAsync()).ErrorCode());
        Assert.Equal((3m, 0m), await kit.BalanceAsync(product, main));
    }

    [Fact]
    public async Task AT_14_Warehouse_Manager_gets_404_for_a_po_of_an_unassigned_warehouse()
    {
        var north = await kit.WarehouseIdAsync("NORTH");
        var product = await kit.ProductAsync();
        var po = await kit.DraftPoAsync(north, (product, 1m, 1m));

        var response = await factory.ClientFor(Users.Warehouse).GetAsync($"/api/v1/purchase-orders/{po.PurchaseOrderId}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("not_found", (await response.JsonAsync()).ErrorCode());
    }

    [Fact]
    public async Task Delete_draft_and_stale_row_version_conflicts()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        var po = await kit.DraftPoAsync(main, (product, 1m, 1m));
        var client = factory.ClientFor(Users.Purchasing);
        var stale = new { rowVersion = B64(po.RowVersion), reason = "x" };
        var put = await client.PutAsJsonAsync($"/api/v1/purchase-orders/{po.PurchaseOrderId}", new
        {
            supplierId = po.SupplierId, warehouseId = main, rowVersion = B64(po.RowVersion),
            lines = new[] { new { productId = product, quantity = 2, unitPrice = 1m, discountPercent = 0, taxRatePercent = 0 } },
        });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var fresh = (await put.JsonAsync()).GetProperty("data").GetProperty("rowVersion").GetString();

        var conflict = await client.SendAsync(Action($"/api/v1/purchase-orders/{po.PurchaseOrderId}/cancel", stale));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("version_conflict", (await conflict.JsonAsync()).ErrorCode());

        var delete = await client.DeleteAsync($"/api/v1/purchase-orders/{po.PurchaseOrderId}?rowVersion={Uri.EscapeDataString(fresh!)}");
        Assert.Equal(HttpStatusCode.OK, delete.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/purchase-orders/{po.PurchaseOrderId}")).StatusCode);
    }

    [Fact]
    public async Task Pdf_endpoints_return_application_pdf()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        var (po, receipt) = await kit.StockAsync(main, product, 6m);
        var so = await kit.ConfirmedSoAsync(main, (product, 2m));
        var dispatch = await kit.DispatchAsync(so, (so.Lines[0].SalesOrderLineId, 2m));

        foreach (var (url, user, name) in new[]
                 {
                     ($"/api/v1/purchase-orders/{po.PurchaseOrderId}/pdf", Users.Purchasing, po.PoNumber),
                     ($"/api/v1/goods-receipts/{receipt.GoodsReceiptId}/pdf", Users.Warehouse, receipt.GrnNumber),
                     ($"/api/v1/sales-dispatches/{dispatch.SalesDispatchId}/pdf", Users.Sales, dispatch.DispatchNumber),
                 })
        {
            var response = await factory.ClientFor(user).GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
            Assert.Contains(name, response.Content.Headers.ContentDisposition?.FileName ?? "");
            var bytes = await response.Content.ReadAsByteArrayAsync();
            Assert.True(bytes.Length > 1000);
            Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        }

        var outOfScope = await factory.ClientFor(Users.Warehouse2).GetAsync($"/api/v1/purchase-orders/{po.PurchaseOrderId}/pdf");
        Assert.Equal(HttpStatusCode.NotFound, outOfScope.StatusCode);
    }

    [Fact]
    public async Task Lists_return_the_list_envelope_with_tabs()
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        var po = await kit.DraftPoAsync(main, (product, 1m, 1m));

        var response = await factory.ClientFor(Users.Purchasing).GetAsync($"/api/v1/purchase-orders?tab=drafts&search={po.PoNumber}&sort=-grandTotal");
        var data = (await response.JsonAsync()).GetProperty("data");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, data.GetProperty("totalCount").GetInt32());
        Assert.Equal(po.PoNumber, data.GetProperty("items")[0].GetProperty("poNumber").GetString());
        foreach (var url in new[] { "/api/v1/goods-receipts", "/api/v1/sales-orders?tab=awaiting-dispatch", "/api/v1/sales-dispatches?sort=-date" })
            Assert.Equal(HttpStatusCode.OK, (await factory.ClientFor(Users.Inventory).GetAsync(url)).StatusCode);
    }
}
