using StockFlow.Web.Inventory;

[assembly: HostingStartup(typeof(InventoryHostingStartup))]

namespace StockFlow.Web.Inventory;

/// <summary>
/// Registers the inventory module's hosted service without editing Program.cs (feature-module rule 2): ASP.NET Core
/// runs IHostingStartup implementations declared in the application assembly at host build time.
/// Backbone follow-up: replace with <c>builder.Services.AddHostedService&lt;ReconciliationBackgroundService&gt;()</c> in Program.cs.
/// </summary>
public sealed class InventoryHostingStartup : IHostingStartup
{
    public void Configure(IWebHostBuilder builder) =>
        builder.ConfigureServices(services => services.AddHostedService<ReconciliationBackgroundService>());
}
