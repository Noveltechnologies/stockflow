using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Imports;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.IntegrationTests.Infrastructure;

namespace StockFlow.IntegrationTests.StockDocs;

/// <summary>/api/v1/stock-adjustments and /api/v1/stock-transfers: permissions, envelopes, Idempotency-Key, PDF; opening-stock import commit.</summary>
[Collection(StockDocsCollection.Name)]
public class StockDocsApiTests(StockFlowWebFactory factory)
{
    private readonly StockDocsKit _kit = new(factory);

    private static HttpRequestMessage Post(string url, object body, Guid? key = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        if (key is { } k) request.Headers.Add("Idempotency-Key", k.ToString());
        return request;
    }

    [Fact]
    public async Task Adjustment_api_create_returns_201_with_location_and_submit_needs_an_Idempotency_Key()
    {
        var main = await _kit.Data.WarehouseIdAsync("MAIN");
        var productId = await _kit.Data.CreateProductAsync(averageCost: 2m);
        var client = factory.ClientFor(Users.Warehouse);

        var created = await client.PostAsJsonAsync("/api/v1/stock-adjustments", new
        {
            warehouseId = main, reason = "Found",
            lines = new[] { new { productId, mode = "Change", quantityChange = 3m } },
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await created.JsonAsync();
        Assert.True(body.GetProperty("success").GetBoolean());
        var data = body.GetProperty("data");
        var id = data.GetProperty("stockAdjustmentId").GetInt32();
        Assert.Equal($"/api/v1/stock-adjustments/{id}", created.Headers.Location!.OriginalString);
        Assert.StartsWith("ADJ-", data.GetProperty("adjustmentNumber").GetString());
        Assert.Equal("Draft", data.GetProperty("status").GetString());
        Assert.Contains("submit", data.GetProperty("allowedActions").EnumerateArray().Select(a => a.GetString()));
        var rowVersion = data.GetProperty("rowVersion").GetString();

        var noKey = await client.SendAsync(Post($"/api/v1/stock-adjustments/{id}/submit", new { rowVersion }));
        Assert.Equal(HttpStatusCode.BadRequest, noKey.StatusCode);
        Assert.Equal(ErrorCodes.ValidationFailed, (await noKey.JsonAsync()).ErrorCode());

        var submitted = await client.SendAsync(Post($"/api/v1/stock-adjustments/{id}/submit", new { rowVersion }, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        Assert.Equal("Posted", (await submitted.JsonAsync()).GetProperty("data").GetProperty("status").GetString());
        Assert.Equal(3m, await _kit.OnHandAsync(productId, main));
    }

    [Fact]
    public async Task Adjustment_api_permissions_scope_and_error_envelope()
    {
        var north = await _kit.Data.WarehouseIdAsync("NORTH");
        var productId = await _kit.Data.CreateProductAsync(averageCost: 2m);
        var draft = await _kit.Adjustments(Users.Warehouse2, s => s.CreateAsync(StockDocsKit.Change(north, AdjustmentReason.Found, productId, 1)));

        var viewer = await factory.ClientFor(Users.Viewer).PostAsJsonAsync("/api/v1/stock-adjustments", new { warehouseId = north, reason = "Found" });
        Assert.Equal(HttpStatusCode.Forbidden, viewer.StatusCode);
        var envelope = await viewer.JsonAsync();
        Assert.False(envelope.GetProperty("success").GetBoolean());
        Assert.Equal(ErrorCodes.Forbidden, envelope.ErrorCode());
        Assert.True(envelope.TryGetProperty("traceId", out _));

        var outOfScope = await factory.ClientFor(Users.Warehouse).GetAsync($"/api/v1/stock-adjustments/{draft.StockAdjustmentId}");
        Assert.Equal(HttpStatusCode.NotFound, outOfScope.StatusCode);
        Assert.Equal(ErrorCodes.NotFound, (await outOfScope.JsonAsync()).ErrorCode());

        var approveByCreator = await factory.ClientFor(Users.Warehouse2).SendAsync(
            Post($"/api/v1/stock-adjustments/{draft.StockAdjustmentId}/approve", new { rowVersion = draft.RowVersion }, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Forbidden, approveByCreator.StatusCode); // no Adjustments.Approve

        var list = await factory.ClientFor(Users.Viewer).GetAsync($"/api/v1/stock-adjustments?search={draft.AdjustmentNumber}");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal(1, (await list.JsonAsync()).GetProperty("data").GetProperty("totalCount").GetInt32());

        var anonymous = await factory.ClientFor(null).GetAsync("/api/v1/stock-adjustments");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task Transfer_api_full_flow_and_pdf_endpoint_returns_application_pdf()
    {
        var main = await _kit.Data.WarehouseIdAsync("MAIN");
        var north = await _kit.Data.WarehouseIdAsync("NORTH");
        var productId = await _kit.Data.CreateProductAsync();
        await _kit.OpeningStockAsync(productId, main, 10, 1m);
        var tom = factory.ClientFor(Users.Warehouse);

        var created = await tom.PostAsJsonAsync("/api/v1/stock-transfers", new
        {
            sourceWarehouseId = main, destinationWarehouseId = north, lines = new[] { new { productId, quantityRequested = 4m } },
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var data = (await created.JsonAsync()).GetProperty("data");
        var id = data.GetProperty("stockTransferId").GetInt32();
        Assert.Equal($"/api/v1/stock-transfers/{id}", created.Headers.Location!.OriginalString);

        var draftPdf = await tom.GetAsync($"/api/v1/stock-transfers/{id}/pdf");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, draftPdf.StatusCode);
        Assert.Equal(ErrorCodes.InvalidTransition, (await draftPdf.JsonAsync()).ErrorCode());

        var submitted = await tom.PostAsJsonAsync($"/api/v1/stock-transfers/{id}/submit", new { rowVersion = data.GetProperty("rowVersion").GetString() });
        var rowVersion = (await submitted.JsonAsync()).GetProperty("data").GetProperty("rowVersion").GetString();
        var approved = await factory.ClientFor(Users.Inventory).PostAsJsonAsync($"/api/v1/stock-transfers/{id}/approve", new { rowVersion });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        var approvedData = (await approved.JsonAsync()).GetProperty("data");
        var itemId = approvedData.GetProperty("lines")[0].GetProperty("stockTransferItemId").GetInt32();

        var dispatchBody = new { lines = new[] { new { stockTransferItemId = itemId, quantityDispatched = 4m } }, rowVersion = approvedData.GetProperty("rowVersion").GetString() };
        var noKey = await tom.PostAsJsonAsync($"/api/v1/stock-transfers/{id}/dispatch", dispatchBody);
        Assert.Equal(HttpStatusCode.BadRequest, noKey.StatusCode);
        var dispatched = await tom.SendAsync(Post($"/api/v1/stock-transfers/{id}/dispatch", dispatchBody, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.OK, dispatched.StatusCode);
        Assert.Equal("InTransit", (await dispatched.JsonAsync()).GetProperty("data").GetProperty("status").GetString());

        var pdf = await factory.ClientFor(Users.Warehouse2).GetAsync($"/api/v1/stock-transfers/{id}/pdf");
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType!.MediaType);
        var bytes = await pdf.Content.ReadAsByteArrayAsync();
        Assert.Equal("%PDF", Encoding.ASCII.GetString(bytes, 0, 4));

        var viewerReceive = await factory.ClientFor(Users.Viewer).SendAsync(Post($"/api/v1/stock-transfers/{id}/receive", new { lines = Array.Empty<object>(), rowVersion }, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.Forbidden, viewerReceive.StatusCode);
    }

    // ------------------------------------------------------------------ opening stock import (M3-09, BR-ADJ-06)

    [Fact]
    public async Task Opening_stock_import_commit_creates_one_posted_adjustment_per_warehouse()
    {
        var a = await _kit.Data.CreateProductAsync();
        var b = await _kit.Data.CreateProductAsync();
        var (skuA, skuB) = (await _kit.Data.ProductAsync(a), await _kit.Data.ProductAsync(b));
        var csv = Encoding.UTF8.GetBytes($"Sku,WarehouseCode,Quantity,UnitCost\n{skuA.Sku},MAIN,10,2\n{skuB.Sku},MAIN,5,4\n{skuA.Sku},NORTH,10,4\n");

        await using (var scope = await factory.ScopeForAsync(Users.Inventory))
        {
            var imports = scope.ServiceProvider.GetRequiredService<IImportService>();
            var dry = await imports.DryRunAsync("opening-stock", csv);
            Assert.True(dry.CanCommit);
            var result = await imports.CommitAsync("opening-stock", csv);
            Assert.Equal(3, result.Created);
        }

        var main = await _kit.Data.WarehouseIdAsync("MAIN");
        var north = await _kit.Data.WarehouseIdAsync("NORTH");
        Assert.Equal(10m, await _kit.OnHandAsync(a, main));
        Assert.Equal(5m, await _kit.OnHandAsync(b, main));
        Assert.Equal(10m, await _kit.OnHandAsync(a, north));
        Assert.Equal(3m, (await _kit.Data.ProductAsync(a)).AverageCost);
        var docs = await _kit.Data.QueryAsync(db => db.StockAdjustments.AsNoTracking()
            .Where(x => x.Reason == AdjustmentReason.OpeningStock && x.Items.Any(i => i.ProductId == a || i.ProductId == b))
            .Select(x => new { x.StockAdjustmentId, x.WarehouseId, x.Status, Lines = x.Items.Count }).ToListAsync());
        Assert.Equal(2, docs.Count);
        Assert.All(docs, d => Assert.Equal(AdjustmentStatus.Posted, d.Status));
        Assert.Equal(2, docs.Single(d => d.WarehouseId == main).Lines);
        Assert.All(await _kit.Data.LedgerAsync(a), t => Assert.Equal(TransactionType.OpeningStock, t.TransactionType));
        Assert.True(await _kit.Data.QueryAsync(db => db.AuditLogs.AnyAsync(l => l.Action == AuditActions.Import && l.EntityId == "opening-stock")));
        var mainDoc = docs.Single(d => d.WarehouseId == main).StockAdjustmentId.ToString();
        Assert.True(await _kit.Data.QueryAsync(db => db.AuditLogs.AnyAsync(l => l.EntityType == "StockAdjustment" && l.EntityId == mainDoc && l.Action == AuditActions.Post)));
    }

    [Fact]
    public async Task Opening_stock_import_commit_is_all_or_nothing()
    {
        var fresh = await _kit.Data.CreateProductAsync();
        var used = await _kit.Data.CreateProductAsync();
        var north = await _kit.Data.WarehouseIdAsync("NORTH");
        var main = await _kit.Data.WarehouseIdAsync("MAIN");
        await _kit.OpeningStockAsync(used, north, 1, 1m); // NORTH row below is not allowed any more
        var rows = new[]
        {
            new OpeningStockImportRow(2, (await _kit.Data.ProductAsync(fresh)).Sku, "MAIN", "10", "2"),
            new OpeningStockImportRow(3, (await _kit.Data.ProductAsync(used)).Sku, "NORTH", "5", "2"),
        };

        await using (var scope = await factory.ScopeForAsync(Users.Inventory))
        {
            var importer = scope.ServiceProvider.GetRequiredService<IOpeningStockImporter>();
            Assert.True(importer.CommitAvailable);
            var error = await Assert.ThrowsAnyAsync<DomainException>(() => importer.CommitAsync(rows));
            Assert.Equal(ErrorCodes.ValidationFailed, error.Code);
        }

        Assert.Null(await _kit.Data.BalanceAsync(fresh, main)); // the valid MAIN row was not posted either
        Assert.False(await _kit.Data.QueryAsync(db => db.StockAdjustmentItems.AnyAsync(i => i.ProductId == fresh)));
        Assert.Equal(1m, await _kit.OnHandAsync(used, north));

        await using (var scope = await factory.ScopeForAsync(Users.Warehouse))
        {
            var importer = scope.ServiceProvider.GetRequiredService<IOpeningStockImporter>();
            Assert.Equal(ErrorCodes.Forbidden, (await Assert.ThrowsAnyAsync<DomainException>(() => importer.CommitAsync(rows[..1]))).Code);
        }
    }
}
