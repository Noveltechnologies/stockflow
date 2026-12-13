using System.Net;
using System.Net.Http.Json;
using StockFlow.IntegrationTests.Infrastructure;

namespace StockFlow.IntegrationTests;

/// <summary>
/// Smoke test for the purchasing and sales screens (S-29..S-38) with the UI-R1 sample-data services
/// (StockFlow:UseMockServices = true, set by the fixture): each route renders for a permitted demo user and is
/// refused for a user without the page permission. Ids are the mock seed's (PO-2026-00127 = 127, GRN-2026-00402 = 402, …).
/// </summary>
[Collection(WebCollection.Name)]
public class OrderScreensSmokeTests(StockFlowWebFactory factory)
{
    private const string Password = StockFlow.Infrastructure.Persistence.DemoDataSeeder.DemoPassword;

    public static TheoryData<string, string, string, string?> Routes => new()
    {
        // route, permitted user, refused user, text the rendered page must contain
        { "/purchase-orders", Users.Purchasing, Users.Sales, "Awaiting approval" },
        { "/purchase-orders?tab=awaiting-approval", Users.Purchasing, Users.Sales, "Open for receipt" },
        { "/purchase-orders?tab=open-for-receipt", Users.Inventory, Users.Sales, "Closed and cancelled" },
        { "/purchase-orders/new", Users.Purchasing, Users.Inventory, "New purchase order" },
        { "/purchase-orders/131/edit", Users.Purchasing, Users.Inventory, "PO-2026-00131" },
        { "/purchase-orders/127", Users.Purchasing, Users.Sales, "Pack-Right Supplies" },
        { "/purchase-orders/127/receipts/new", Users.Inventory, Users.Purchasing, "Receive goods" },
        { "/goods-receipts", Users.Purchasing, Users.Sales, "Goods receipts" },
        { "/goods-receipts/402", Users.Purchasing, Users.Sales, "GRN-2026-00402" },
        { "/goods-receipts/419/edit", Users.Inventory, Users.Purchasing, "GRN-2026-00419" },
        { "/sales-orders", Users.Sales, Users.Purchasing, "Awaiting dispatch" },
        { "/sales-orders?tab=awaiting-dispatch", Users.Sales, Users.Purchasing, "New sales order" },
        { "/sales-orders/new", Users.Sales, Users.Inventory, "New sales order" },
        { "/sales-orders/242/edit", Users.Sales, Users.Inventory, "SO-2026-00242" },
        { "/sales-orders/236", Users.Sales, Users.Purchasing, "Thornbury Automotive" },
        { "/sales-orders/236/dispatches/new", Users.Inventory, Users.Sales, "Dispatch goods" },
        { "/dispatches", Users.Sales, Users.Purchasing, "Dispatches" },
        { "/dispatches/720", Users.Sales, Users.Purchasing, "DSP-2026-00720" },
        { "/dispatches/744/edit", Users.Inventory, Users.Sales, "DSP-2026-00744" },
    };

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task Route_renders_for_a_permitted_user(string route, string permitted, string refused, string? expectedText)
    {
        _ = refused;
        var response = await factory.ClientFor(permitted).GetAsync(route);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        if (expectedText is not null) Assert.Contains(expectedText, html);
        Assert.DoesNotContain("sf-error-banner", html);
        Assert.Contains("Sample data", html);
    }

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task Route_is_refused_without_the_page_permission(string route, string permitted, string refused, string? expectedText)
    {
        _ = permitted;
        _ = expectedText;
        // Real Identity cookie (no test header): the production path redirects a signed-in user without the page
        // permission to /access-denied. (The test scheme answers 403, which the status-code pages re-execute.)
        var client = factory.ClientFor(null);
        var signIn = await client.PostAsJsonAsync("/api/v1/auth/sign-in", new { email = refused, password = Password });
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);

        var response = await client.GetAsync(route);

        Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Redirect or HttpStatusCode.Found,
            $"{route} as {refused}: expected 403 or a redirect, got {(int)response.StatusCode}.");
        if (response.StatusCode != HttpStatusCode.Forbidden)
            Assert.StartsWith("/access-denied", response.Headers.Location!.OriginalString.Replace("http://localhost", ""));
    }

    [Theory]
    [InlineData("/purchase-orders")]
    [InlineData("/sales-orders/236")]
    public async Task Anonymous_users_are_sent_to_sign_in(string route)
    {
        var response = await factory.ClientFor(null).GetAsync(route);

        Assert.True(response.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.Found or HttpStatusCode.Unauthorized);
    }
}
