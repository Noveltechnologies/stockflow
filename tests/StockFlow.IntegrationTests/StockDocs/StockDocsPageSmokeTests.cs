using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Identity;
using StockFlow.IntegrationTests.Infrastructure;
using StockFlow.Web.Mocks.StockDocs;

namespace StockFlow.IntegrationTests.StockDocs;

/// <summary>
/// Smoke test for the adjustment and transfer screens (S-23..S-28) on the in-memory mocks: each route renders
/// (prerendered HTML; grids load after the circuit starts, so list routes are checked by their tabs) for a permitted user and is refused for a user without the page permission. The mocks are
/// enabled here through <see cref="StockDocsMockRegistration"/>, not Program.cs.
/// </summary>
[Collection(WebCollection.Name)]
public class StockDocsPageSmokeTests(StockFlowWebFactory factory)
{
    /// <summary>A signed-in user with no role at all, so no Inventory.View.</summary>
    private const string NoRoleUser = "noroles.stockdocs@stockflow.local";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static WebApplicationFactory<Program>? _mocked;

    private async Task<WebApplicationFactory<Program>> MockedAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_mocked is not null) return _mocked;
            var mocked = factory.WithWebHostBuilder(b =>
            {
                b.UseSetting("StockFlow:UseMockServices", "true");
                b.ConfigureTestServices(services =>
                {
                    var config = new ConfigurationBuilder()
                        .AddInMemoryCollection(new Dictionary<string, string?> { ["StockFlow:UseMockServices"] = "true" })
                        .Build();
                    services.AddStockDocsMocksIfMissing(config);
                });
            });

            await using var scope = mocked.Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            if (await users.FindByEmailAsync(NoRoleUser) is null)
            {
                var result = await users.CreateAsync(new ApplicationUser
                {
                    UserName = NoRoleUser, Email = NoRoleUser, EmailConfirmed = true, FullName = "No Roles",
                }, StockFlow.Infrastructure.Persistence.DemoDataSeeder.DemoPassword);
                Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Description)));
            }
            return _mocked = mocked;
        }
        finally { Gate.Release(); }
    }

    private async Task<HttpResponseMessage> GetAsync(string email, string url)
    {
        var client = (await MockedAsync()).CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, email);
        return await client.GetAsync(url);
    }

    [Theory]
    [InlineData(Users.Inventory, "/adjustments", "To approve")]
    [InlineData(Users.Inventory, "/adjustments?tab=awaiting-approval", "Drafts (mine)")]
    [InlineData(Users.Inventory, "/adjustments/new", "New adjustment")]
    [InlineData(Users.Warehouse, "/adjustments/100/edit", "ADJ-2026-00100")]
    [InlineData(Users.Inventory, "/adjustments/95", "Count correction")]
    [InlineData(Users.Viewer, "/adjustments/92", "ADJ-2026-00092")]
    [InlineData(Users.Inventory, "/transfers", "Variance review")]
    [InlineData(Users.Warehouse2, "/transfers?tab=in-transit", "To receive")]
    [InlineData(Users.Warehouse, "/transfers/new", "New transfer")]
    [InlineData(Users.Warehouse, "/transfers/54/edit", "TRF-2026-00054")]
    [InlineData(Users.Inventory, "/transfers/48", "Variance Review")]
    [InlineData(Users.Viewer, "/transfers/51", "TRF-2026-00051")]
    public async Task Route_renders_for_a_permitted_user(string email, string url, string expectedText)
    {
        var response = await GetAsync(email, url);
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(expectedText, html);
        Assert.DoesNotContain("Something went wrong", html);
    }

    [Theory]
    [InlineData(Users.Viewer, "/adjustments/new")]
    [InlineData(Users.Viewer, "/adjustments/98/edit")]
    [InlineData(Users.Viewer, "/transfers/new")]
    [InlineData(Users.Viewer, "/transfers/54/edit")]
    [InlineData(NoRoleUser, "/adjustments")]
    [InlineData(NoRoleUser, "/adjustments/95")]
    [InlineData(NoRoleUser, "/transfers")]
    [InlineData(NoRoleUser, "/transfers/51")]
    public async Task Route_is_refused_without_the_page_permission(string email, string url)
    {
        var response = await GetAsync(email, url);
        var html = await response.Content.ReadAsStringAsync();

        // The policy forbids (403); outside /api the host re-executes status codes to the not-found page.
        Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound,
            $"Expected 403/404 for {email} on {url}, got {(int)response.StatusCode}.");
        Assert.DoesNotContain("ADJ-2026-", html);
        Assert.DoesNotContain("TRF-2026-", html);
    }
}
