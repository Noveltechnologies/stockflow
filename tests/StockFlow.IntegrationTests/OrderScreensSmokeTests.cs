using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using StockFlow.IntegrationTests.Infrastructure;
using StockFlow.IntegrationTests.Orders;

namespace StockFlow.IntegrationTests;

/// <summary>
/// Smoke test for the purchasing and sales screens (S-29..S-38) on the real services (the fixture still sets
/// StockFlow:UseMockServices = true, which must not matter now): each route renders for a permitted demo user and is
/// refused for a user without the page permission. Route tokens ({poOpen}, {grn}, …) are real documents seeded once
/// per test database through the services.
/// </summary>
[Collection(WebCollection.Name)]
public class OrderScreensSmokeTests(StockFlowWebFactory factory)
{
    private const string Password = StockFlow.Infrastructure.Persistence.DemoDataSeeder.DemoPassword;
    private static readonly ConcurrentDictionary<StockFlowWebFactory, Lazy<Task<Dictionary<string, string>>>> Seeds = new();

    public static TheoryData<string, string, string, string?> Routes => new()
    {
        // route, permitted user, refused user, text the rendered page must contain (list grids load rows after prerender)
        { "/purchase-orders", Users.Purchasing, Users.Sales, "Awaiting approval" },
        { "/purchase-orders?tab=awaiting-approval", Users.Purchasing, Users.Sales, "Open for receipt" },
        { "/purchase-orders?tab=open-for-receipt", Users.Inventory, Users.Sales, "Closed and cancelled" },
        { "/purchase-orders/new", Users.Purchasing, Users.Inventory, "New purchase order" },
        { "/purchase-orders/{poDraft}/edit", Users.Purchasing, Users.Inventory, "{poDraftNumber}" },
        { "/purchase-orders/{poOpen}", Users.Purchasing, Users.Sales, "{supplierName}" },
        { "/purchase-orders/{poOpen}/receipts/new", Users.Inventory, Users.Purchasing, "Receive goods" },
        { "/goods-receipts", Users.Purchasing, Users.Sales, "Goods receipts" },
        { "/goods-receipts/{grn}", Users.Purchasing, Users.Sales, "{grnNumber}" },
        { "/goods-receipts/{grnDraft}/edit", Users.Inventory, Users.Purchasing, "{grnDraftNumber}" },
        { "/sales-orders", Users.Sales, Users.Purchasing, "Awaiting dispatch" },
        { "/sales-orders?tab=awaiting-dispatch", Users.Sales, Users.Purchasing, "New sales order" },
        { "/sales-orders/new", Users.Sales, Users.Inventory, "New sales order" },
        { "/sales-orders/{soDraft}/edit", Users.Sales, Users.Inventory, "{soDraftNumber}" },
        { "/sales-orders/{soOpen}", Users.Sales, Users.Purchasing, "{customerName}" },
        { "/sales-orders/{soOpen}/dispatches/new", Users.Inventory, Users.Sales, "Dispatch goods" },
        { "/dispatches", Users.Sales, Users.Purchasing, "Dispatches" },
        { "/dispatches/{dsp}", Users.Sales, Users.Purchasing, "{dspNumber}" },
        { "/dispatches/{dspDraft}/edit", Users.Inventory, Users.Sales, "{dspDraftNumber}" },
    };

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task Route_renders_for_a_permitted_user(string route, string permitted, string refused, string? expectedText)
    {
        _ = refused;
        var tokens = await SeedAsync();
        var response = await factory.ClientFor(permitted).GetAsync(Resolve(route, tokens));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        if (expectedText is not null) Assert.Contains(WebUtility.HtmlEncode(Resolve(expectedText, tokens)), html);
        Assert.DoesNotContain("sf-error-banner", html);
        Assert.DoesNotContain("Sample data", html);
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task Route_is_refused_without_the_page_permission(string route, string permitted, string refused, string? expectedText)
    {
        _ = permitted;
        _ = expectedText;
        var tokens = await SeedAsync();
        // Real Identity cookie (no test header): the production path redirects a signed-in user without the page
        // permission to /access-denied. (The test scheme answers 403, which the status-code pages re-execute.)
        var client = factory.ClientFor(null);
        var signIn = await client.PostAsJsonAsync("/api/v1/auth/sign-in", new { email = refused, password = Password });
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);

        var response = await client.GetAsync(Resolve(route, tokens));

        Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Redirect or HttpStatusCode.Found,
            $"{route} as {refused}: expected 403 or a redirect, got {(int)response.StatusCode}.");
        if (response.StatusCode != HttpStatusCode.Forbidden)
            Assert.StartsWith("/access-denied", response.Headers.Location!.OriginalString.Replace("http://localhost", ""));
    }

    [Theory]
    [InlineData("/purchase-orders")]
    [InlineData("/sales-orders/{soOpen}")]
    public async Task Anonymous_users_are_sent_to_sign_in(string route)
    {
        var response = await factory.ClientFor(null).GetAsync(Resolve(route, await SeedAsync()));

        Assert.True(response.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Found or HttpStatusCode.Unauthorized);
    }

    private static string Resolve(string text, Dictionary<string, string> tokens) =>
        tokens.Aggregate(text, (t, kv) => t.Replace("{" + kv.Key + "}", kv.Value));

    private Task<Dictionary<string, string>> SeedAsync() =>
        Seeds.GetOrAdd(factory, f => new Lazy<Task<Dictionary<string, string>>>(() => CreateSeedAsync(new OrderTestKit(f)))).Value;

    /// <summary>
    /// One product in MAIN with a partially received PO (posted + draft receipt), a draft PO, a partially dispatched SO
    /// (posted + draft dispatch) and a draft SO.
    /// </summary>
    private static async Task<Dictionary<string, string>> CreateSeedAsync(OrderTestKit kit)
    {
        var main = await kit.WarehouseIdAsync("MAIN");
        var product = await kit.ProductAsync();
        var poOpen = await kit.ApprovedPoAsync(main, (product, 20m, 2m));
        var line = poOpen.Lines[0].PurchaseOrderLineId;
        var grn = await kit.ReceiveAsync(poOpen, (line, 10m));
        var grnDraft = await kit.DraftReceiptAsync(poOpen, Users.Inventory, (line, 2m));
        var poDraft = await kit.DraftPoAsync(main, (product, 1m, 2m));

        var soOpen = await kit.ConfirmedSoAsync(main, (product, 6m));
        var dsp = await kit.DispatchAsync(soOpen, (soOpen.Lines[0].SalesOrderLineId, 2m));
        var dspDraft = await kit.DraftDispatchAsync(soOpen, (soOpen.Lines[0].SalesOrderLineId, 1m));
        var soDraft = await kit.DraftSoAsync(main, (product, 1m));

        return new Dictionary<string, string>
        {
            ["poOpenNumber"] = poOpen.PoNumber, ["poOpen"] = poOpen.PurchaseOrderId.ToString(), ["supplierName"] = poOpen.SupplierName,
            ["poDraftNumber"] = poDraft.PoNumber, ["poDraft"] = poDraft.PurchaseOrderId.ToString(),
            ["grnNumber"] = grn.GrnNumber, ["grn"] = grn.GoodsReceiptId.ToString(),
            ["grnDraftNumber"] = grnDraft.GrnNumber, ["grnDraft"] = grnDraft.GoodsReceiptId.ToString(),
            ["soOpenNumber"] = soOpen.SoNumber, ["soOpen"] = soOpen.SalesOrderId.ToString(), ["customerName"] = soOpen.CustomerName,
            ["soDraftNumber"] = soDraft.SoNumber, ["soDraft"] = soDraft.SalesOrderId.ToString(),
            ["dspNumber"] = dsp.DispatchNumber, ["dsp"] = dsp.SalesDispatchId.ToString(),
            ["dspDraftNumber"] = dspDraft.DispatchNumber, ["dspDraft"] = dspDraft.SalesDispatchId.ToString(),
        };
    }
}
