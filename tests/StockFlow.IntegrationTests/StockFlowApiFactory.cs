using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace StockFlow.IntegrationTests;

/// <summary>
/// Boots the real API in-memory. Uses the "Testing" environment so developer user-secrets are not loaded.
/// The connection string points at an unreachable server: Sprint 1 tests cover only DB-independent behaviour.
/// Database-backed tests arrive with the first entities (Sprint 2+).
/// </summary>
public sealed class StockFlowApiFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:StockFlow",
            "Server=127.0.0.1,1;Database=StockFlowTests;User Id=sa;Password=unused;TrustServerCertificate=True;Connect Timeout=1");
    }
}
