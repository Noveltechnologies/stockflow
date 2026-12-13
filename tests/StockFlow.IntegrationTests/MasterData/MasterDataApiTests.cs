using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using StockFlow.IntegrationTests.Infrastructure;
using static StockFlow.IntegrationTests.MasterData.MasterDataArrange;

namespace StockFlow.IntegrationTests.MasterData;

[Collection(WebCollection.Name)]
public class MasterDataApiTests(StockFlowWebFactory factory)
{
    [Theory]
    [InlineData(Users.Viewer)]
    [InlineData(Users.Sales)]
    public async Task Creating_a_product_without_Products_Manage_is_403(string user)
    {
        var response = await factory.ClientFor(user).PostAsJsonAsync("/api/v1/products", new { sku = "X1", name = "X", categoryId = 1, unitOfMeasureId = 1 });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("forbidden", (await response.JsonAsync()).ErrorCode());
    }

    [Fact]
    public async Task Product_list_and_detail_are_readable_with_MasterData_View()
    {
        var product = await factory.CreateProductAsync();
        var client = factory.ClientFor(Users.Viewer);

        var list = await client.GetAsync($"/api/v1/products?search={product.Sku}");
        var detail = await (await client.GetAsync($"/api/v1/products/{product.ProductId}")).JsonAsync();

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Contains(product.Sku, await list.Content.ReadAsStringAsync());
        Assert.Equal(product.Sku, detail.GetProperty("data").GetProperty("sku").GetString());
        Assert.Equal(0, detail.GetProperty("data").GetProperty("allowedActions").GetArrayLength());
    }

    [Fact]
    public async Task Put_with_stale_row_version_returns_409_version_conflict()
    {
        var product = await factory.CreateProductAsync();
        var client = factory.ClientFor(Users.Inventory);
        object Body(string name) => new
        {
            sku = product.Sku, name, categoryId = product.CategoryId, unitOfMeasureId = product.UnitOfMeasureId, minimumStock = 0,
            rowVersion = Convert.ToBase64String(product.RowVersion),
        };

        var first = await client.PutAsJsonAsync($"/api/v1/products/{product.ProductId}", Body("One"));
        var second = await client.PutAsJsonAsync($"/api/v1/products/{product.ProductId}", Body("Two"));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("version_conflict", (await second.JsonAsync()).ErrorCode());
    }

    [Fact]
    public async Task Blocked_deactivation_returns_422_with_the_blockers()
    {
        var product = await factory.CreateProductAsync();
        await factory.AddStockAsync(product.ProductId, await factory.WarehouseIdAsync("MAIN"), 2);
        var client = factory.ClientFor(Users.Inventory);

        var check = await (await client.GetAsync($"/api/v1/products/{product.ProductId}/deactivation-check")).JsonAsync();
        var response = await client.PostAsJsonAsync($"/api/v1/products/{product.ProductId}/deactivate", new { rowVersion = Convert.ToBase64String(product.RowVersion) });

        Assert.False(check.GetProperty("data").GetProperty("canDeactivate").GetBoolean());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("invalid_transition", (await response.JsonAsync()).ErrorCode());
    }

    [Fact]
    public async Task Product_stock_endpoint_hides_warehouses_outside_scope()
    {
        var product = await factory.CreateProductAsync();
        await factory.AddStockAsync(product.ProductId, await factory.WarehouseIdAsync("SOUTH"), 5);

        var body = await (await factory.ClientFor(Users.Warehouse).GetAsync($"/api/v1/products/{product.ProductId}/stock")).JsonAsync();

        Assert.Equal(0, body.GetProperty("data").GetArrayLength());
    }

    [Fact]
    public async Task Supplier_purchase_orders_endpoint_lists_open_orders_in_scope()
    {
        var product = await factory.CreateProductAsync();
        var (po, supplierId) = await factory.AddOpenPurchaseOrderAsync(product.ProductId, await factory.WarehouseIdAsync("MAIN"));

        var body = await (await factory.ClientFor(Users.Purchasing).GetAsync($"/api/v1/suppliers/{supplierId}/purchase-orders")).JsonAsync();

        Assert.Contains(po, body.GetRawText());
    }

    [Fact]
    public async Task Import_dry_run_accepts_multipart_upload_without_antiforgery_token()
    {
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.UTF8.GetBytes($"Code,Name\n{Unique("M")[..8]},Multipart unit\n"));
        file.Headers.ContentType = new("text/csv");
        content.Add(file, "file", "units.csv");

        var response = await factory.ClientFor(Users.Inventory).PostAsync("/api/v1/imports/units/dry-run", content);
        var body = await response.JsonAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(body.GetProperty("data").GetProperty("canCommit").GetBoolean());
    }

    [Fact]
    public async Task Import_commit_without_a_file_is_400_and_template_download_is_csv()
    {
        var client = factory.ClientFor(Users.Inventory);

        var missing = await client.PostAsync("/api/v1/imports/units/commit", new MultipartFormDataContent { { new StringContent("x"), "other" } });
        var template = await client.GetAsync("/api/v1/imports/templates/products");

        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal("text/csv", template.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("Sku,Name,Category,SubCategory,UnitCode", Encoding.UTF8.GetString((await template.Content.ReadAsByteArrayAsync()).AsSpan(3)));
    }

    [Fact]
    public async Task Opening_stock_import_needs_Inventory_OpeningStock()
    {
        var content = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes("Sku,WarehouseCode,Quantity,UnitCost\nA,MAIN,1,1\n")), "file", "o.csv" } };

        var response = await factory.ClientFor(Users.Purchasing).PostAsync("/api/v1/imports/opening-stock/dry-run", content);

        Assert.True(response.StatusCode is HttpStatusCode.Forbidden, response.StatusCode.ToString());
    }

    [Fact]
    public async Task Search_endpoint_requires_a_view_permission_and_returns_results()
    {
        var product = await factory.CreateProductAsync();

        var hits = await (await factory.ClientFor(Users.Viewer).GetAsync($"/api/v1/search?q={product.Sku}")).JsonAsync();

        Assert.Contains(hits.GetProperty("data").EnumerateArray(), h => h.GetProperty("url").GetString() == $"/products/{product.ProductId}");
    }

    [Fact]
    public async Task Export_returns_an_xlsx_file()
    {
        var response = await factory.ClientFor(Users.Inventory).GetAsync("/api/v1/products/export?format=xlsx");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", response.Content.Headers.ContentType?.MediaType);
    }
}
