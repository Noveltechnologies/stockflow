using StockFlow.IntegrationTests.Infrastructure;

namespace StockFlow.IntegrationTests.Inventory;

/// <summary>
/// Inventory tests get their own database: they create warehouses, roles and many postings, which would leak into
/// tests of the shared "web" collection that assert on seeded data (e.g. the warehouse list of an all-scope user).
/// </summary>
[CollectionDefinition(Name)]
public sealed class InventoryCollection : ICollectionFixture<StockFlowWebFactory>
{
    public const string Name = "inventory";
}
