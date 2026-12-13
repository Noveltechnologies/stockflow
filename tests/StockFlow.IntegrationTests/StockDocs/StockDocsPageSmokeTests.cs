using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Adjustments.Contracts;
using StockFlow.Application.Identity;
using StockFlow.Application.Transfers.Contracts;
using StockFlow.Domain.Enums;
using StockFlow.IntegrationTests.Infrastructure;
using StockFlow.Web.Mocks.StockDocs;

namespace StockFlow.IntegrationTests.StockDocs;

/// <summary>
/// Smoke test for the adjustment and transfer screens (S-23..S-28) on the REAL services (the in-memory mocks step
/// aside once real implementations are registered, even with StockFlow:UseMockServices=true): each route renders
/// (prerendered HTML; grids load after the circuit starts, so list routes are checked by their tabs) for a permitted
/// user and is refused for a user without the page permission. Documents are seeded through the services.
/// </summary>
[Collection(StockDocsCollection.Name)]
public class StockDocsPageSmokeTests(StockFlowWebFactory factory)
{
    /// <summary>A signed-in user with no role at all, so no Inventory.View.</summary>
    private const string NoRoleUser = "noroles.stockdocs@stockflow.local";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static (StockFlowWebFactory Factory, Dictionary<string, string> Tokens)? _seeded;

    /// <summary>Seeds one document per screen state once and returns tokens ({adj.draft} → id, {adj.draft.number} → number, ...).</summary>
    private async Task<Dictionary<string, string>> SeedAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (_seeded is { } s && ReferenceEquals(s.Factory, factory)) return s.Tokens;
            var kit = new StockDocsKit(factory);
            var main = await kit.Data.WarehouseIdAsync("MAIN");
            var north = await kit.Data.WarehouseIdAsync("NORTH");
            var productId = await kit.Data.CreateProductAsync();
            await kit.OpeningStockAsync(productId, main, 50, 2m);
            var tokens = new Dictionary<string, string>();
            void Add(string name, int id, string number) { tokens[$"{{{name}}}"] = id.ToString(); tokens[$"{{{name}.number}}"] = number; }

            var draft = await kit.Adjustments(Users.Warehouse, a => a.CreateAsync(StockDocsKit.Change(main, AdjustmentReason.Found, productId, 1)));
            Add("adj.draft", draft.StockAdjustmentId, draft.AdjustmentNumber);
            var counted = await kit.CreateAndSubmitAsync(Users.Warehouse, StockDocsKit.Counted(main, productId, 45));
            Add("adj.submitted", counted.StockAdjustmentId, counted.AdjustmentNumber);

            var trfDraft = await kit.Transfers(Users.Warehouse, t => t.CreateAsync(new TransferSaveRequest
            {
                SourceWarehouseId = main, DestinationWarehouseId = north, Lines = [new TransferLineRequest(productId, 2)],
            }));
            Add("trf.draft", trfDraft.StockTransferId, trfDraft.TransferNumber);
            var approved = await kit.ApprovedTransferAsync(main, north, productId, 5);
            var inTransit = await kit.Transfers(Users.Warehouse, t => t.DispatchAsync(approved.StockTransferId,
                new TransferDispatchRequest([new TransferDispatchLine(approved.Lines[0].StockTransferItemId, 5)], approved.RowVersion), Guid.NewGuid()));
            var variance = await kit.Transfers(Users.Warehouse2, t => t.ReceiveAsync(inTransit.StockTransferId,
                new TransferReceiveRequest([new TransferReceiveLine(inTransit.Lines[0].StockTransferItemId, 4, "One damaged")], inTransit.RowVersion), Guid.NewGuid()));
            Add("trf.variance", variance.StockTransferId, variance.TransferNumber);

            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
                if (await users.FindByEmailAsync(NoRoleUser) is null)
                {
                    var result = await users.CreateAsync(new ApplicationUser
                    {
                        UserName = NoRoleUser, Email = NoRoleUser, EmailConfirmed = true, FullName = "No Roles",
                    }, StockFlow.Infrastructure.Persistence.DemoDataSeeder.DemoPassword);
                    Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Description)));
                }
            }
            _seeded = (factory, tokens);
            return tokens;
        }
        finally { Gate.Release(); }
    }

    private async Task<(HttpResponseMessage Response, string Html, Dictionary<string, string> Tokens)> GetAsync(string email, string url)
    {
        var tokens = await SeedAsync();
        foreach (var (token, value) in tokens) url = url.Replace(token, value);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, email);
        var response = await client.GetAsync(url);
        return (response, await response.Content.ReadAsStringAsync(), tokens);
    }

    [Fact]
    public void Real_services_are_registered_and_the_mocks_step_aside()
    {
        // The factory runs with StockFlow:UseMockServices=true; the stockdocs mocks must not be registered.
        using var scope = factory.Services.CreateScope();
        Assert.Null(scope.ServiceProvider.GetService<MockStockDocsStore>());
        Assert.Null(scope.ServiceProvider.GetService<MockStockAdjustmentService>());
        Assert.Null(scope.ServiceProvider.GetService<MockStockTransferService>());

        var services = new ServiceCollection();
        services.AddScoped<IStockAdjustmentService, StockFlow.Application.Adjustments.StockAdjustmentService>();
        services.AddScoped<IStockTransferService, StockFlow.Application.Transfers.StockTransferService>();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [StockDocsMockRegistration.SettingKey] = "true" }).Build();
        services.AddStockDocsMocksIfMissing(config);
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(MockStockDocsStore) || d.ServiceType == typeof(MockStockAdjustmentService));
    }

    [Theory]
    [InlineData(Users.Inventory, "/adjustments", "To approve")]
    [InlineData(Users.Inventory, "/adjustments?tab=awaiting-approval", "Drafts (mine)")]
    [InlineData(Users.Inventory, "/adjustments/new", "New adjustment")]
    [InlineData(Users.Warehouse, "/adjustments/{adj.draft}/edit", "{adj.draft.number}")]
    [InlineData(Users.Inventory, "/adjustments/{adj.submitted}", "Count correction")]
    [InlineData(Users.Viewer, "/adjustments/{adj.submitted}", "{adj.submitted.number}")]
    [InlineData(Users.Inventory, "/transfers", "Variance review")]
    [InlineData(Users.Warehouse2, "/transfers?tab=in-transit", "To receive")]
    [InlineData(Users.Warehouse, "/transfers/new", "New transfer")]
    [InlineData(Users.Warehouse, "/transfers/{trf.draft}/edit", "{trf.draft.number}")]
    [InlineData(Users.Inventory, "/transfers/{trf.variance}", "Variance Review")]
    [InlineData(Users.Viewer, "/transfers/{trf.variance}", "{trf.variance.number}")]
    public async Task Route_renders_for_a_permitted_user(string email, string url, string expectedText)
    {
        var (response, html, tokens) = await GetAsync(email, url);
        foreach (var (token, value) in tokens) expectedText = expectedText.Replace(token, value);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(expectedText, html);
        Assert.DoesNotContain("Something went wrong", html);
    }

    [Theory]
    [InlineData(Users.Viewer, "/adjustments/new")]
    [InlineData(Users.Viewer, "/adjustments/{adj.draft}/edit")]
    [InlineData(Users.Viewer, "/transfers/new")]
    [InlineData(Users.Viewer, "/transfers/{trf.draft}/edit")]
    [InlineData(NoRoleUser, "/adjustments")]
    [InlineData(NoRoleUser, "/adjustments/{adj.submitted}")]
    [InlineData(NoRoleUser, "/transfers")]
    [InlineData(NoRoleUser, "/transfers/{trf.variance}")]
    public async Task Route_is_refused_without_the_page_permission(string email, string url)
    {
        var (response, html, _) = await GetAsync(email, url);

        // The policy forbids (403); outside /api the host re-executes status codes to the not-found page.
        Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound,
            $"Expected 403/404 for {email} on {url}, got {(int)response.StatusCode}.");
        Assert.DoesNotContain("ADJ-2", html);
        Assert.DoesNotContain("TRF-2", html);
    }
}
