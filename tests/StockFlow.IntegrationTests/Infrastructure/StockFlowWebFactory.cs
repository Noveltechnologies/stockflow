using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Identity;
using StockFlow.Infrastructure.Persistence;
using StockFlow.Infrastructure.Security;

namespace StockFlow.IntegrationTests.Infrastructure;

/// <summary>
/// Boots the real StockFlow.Web host in memory against a fresh SQL Server database StockFlow_Test_{guid}, created
/// by the real migrations plus the demo seed (users, warehouses), and dropped when the collection finishes.
/// Share it through <c>[Collection(WebCollection.Name)]</c>. See docs/architecture/feature-module-guide.md.
/// </summary>
public sealed class StockFlowWebFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public string DatabaseName { get; } = $"StockFlow_Test_{Guid.NewGuid():N}";

    public string ConnectionString => TestDatabase.ForDatabase(DatabaseName);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:StockFlow", ConnectionString);
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Seed:DemoData", "true");
        builder.UseSetting("RateLimiting:SignInPerMinute", "1000");
        builder.UseSetting("RateLimiting:ApiPerUserPerMinute", "10000");
        builder.UseSetting("StockFlow:UseMockServices", "true"); // UI-R1 sample data for services not built yet (only fills gaps)

        builder.ConfigureTestServices(services =>
        {
            services.AddControllers().AddApplicationPart(typeof(StockFlowWebFactory).Assembly);
            services.AddAuthentication()
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { })
                .AddPolicyScheme("TestOrCookie", "Test header or Identity cookie", o =>
                    o.ForwardDefaultSelector = ctx => ctx.Request.Headers.ContainsKey(TestAuthHandler.UserHeader)
                        ? TestAuthHandler.SchemeName
                        : IdentityConstants.ApplicationScheme);
            services.PostConfigure<AuthenticationOptions>(o =>
            {
                o.DefaultScheme = "TestOrCookie";
                o.DefaultAuthenticateScheme = "TestOrCookie";
                o.DefaultChallengeScheme = "TestOrCookie";
                o.DefaultForbidScheme = "TestOrCookie";
            });
        });
    }

    /// <summary>HTTP client acting as a seeded user (email), or anonymous when null. Redirects are not followed.</summary>
    public HttpClient ClientFor(string? email)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        if (email is not null) client.DefaultRequestHeaders.Add(TestAuthHandler.UserHeader, email);
        return client;
    }

    /// <summary>
    /// A DI scope whose ICurrentUser is the given seeded user (or anonymous), marked as an operation scope: services
    /// resolve to their real implementations and share this scope's DbContext — as code inside a service does.
    /// With <paramref name="operation"/> false the scope behaves like a Blazor circuit or controller: services are
    /// operation proxies and every call gets its own scope.
    /// </summary>
    public async Task<AsyncServiceScope> ScopeForAsync(string? email, bool operation = true)
    {
        var scope = Services.CreateAsyncScope();
        var principal = new ClaimsPrincipal(new ClaimsIdentity());
        if (email is not null)
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await users.FindByEmailAsync(email) ?? throw new InvalidOperationException($"No seeded user {email}.");
            principal = await scope.ServiceProvider.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>().CreateAsync(user);
        }
        scope.ServiceProvider.GetRequiredService<CurrentUser>().Impersonate(principal);
        scope.ServiceProvider.GetRequiredService<StockFlow.Application.Common.OperationScopeMarker>().IsActive = operation;
        return scope;
    }

    public StockFlowDbContext Db(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<StockFlowDbContext>();

    public async Task InitializeAsync()
    {
        // Touch Services to build the host: Program migrates and seeds the new database.
        _ = Services;
        await Task.CompletedTask;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        await TestDatabase.DropAsync(DatabaseName);
    }
}

[CollectionDefinition(Name)]
public sealed class WebCollection : ICollectionFixture<StockFlowWebFactory>
{
    public const string Name = "web";
}

/// <summary>Seeded demo users (DemoDataSeeder).</summary>
public static class Users
{
    public const string Admin = "admin@stockflow.local";
    public const string Inventory = "inventory@stockflow.local";
    public const string Warehouse = "warehouse@stockflow.local";   // MAIN only
    public const string Warehouse2 = "warehouse2@stockflow.local"; // NORTH only
    public const string Purchasing = "purchasing@stockflow.local"; // MAIN, NORTH
    public const string Sales = "sales@stockflow.local";           // MAIN, SOUTH
    public const string Viewer = "viewer@stockflow.local";
}
