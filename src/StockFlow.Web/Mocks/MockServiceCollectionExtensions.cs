using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Common;
using StockFlow.Application.Lookups;
using StockFlow.Application.Purchasing.Contracts;
using StockFlow.Application.Sales.Contracts;

namespace StockFlow.Web.Mocks;

/// <summary>Which application-service interfaces are answered by mocks (drives the shell's "Sample data" badge).</summary>
public sealed class MockServiceRegistry
{
    private readonly HashSet<Type> _active = [];

    public IReadOnlyCollection<Type> Active => _active;

    public bool AnyActive => _active.Count > 0;

    public void Add(Type contract) => _active.Add(contract);
}

/// <summary>
/// UI-R1: mock implementations of application-service interfaces, switched on by <c>StockFlow:UseMockServices</c>.
/// A mock is registered only when no real implementation of its interface is registered, so each backend milestone
/// replaces its mock with no page change. Call after <c>AddApplication()</c>.
/// </summary>
public static class MockServiceCollectionExtensions
{
    public const string ConfigKey = "StockFlow:UseMockServices";

    public static IServiceCollection AddMockServicesIfMissing(this IServiceCollection services, IConfiguration configuration)
    {
        var registry = new MockServiceRegistry();
        services.AddSingleton(registry);
        if (!configuration.GetValue(ConfigKey, false)) return services;

        services.AddOrderMocksIfMissing(registry);
        return services;
    }

    /// <summary>Purchasing and sales: purchase orders, goods receipts, sales orders, dispatches (+ sample catalogue for the pickers).</summary>
    public static IServiceCollection AddOrderMocksIfMissing(this IServiceCollection services, MockServiceRegistry registry)
    {
        var added = false;
        added |= TryAddMock<IPurchaseOrderService, MockPurchaseOrderService>(services, registry);
        added |= TryAddMock<IGoodsReceiptService, MockGoodsReceiptService>(services, registry);
        added |= TryAddMock<ISalesOrderService, MockSalesOrderService>(services, registry);
        added |= TryAddMock<ISalesDispatchService, MockSalesDispatchService>(services, registry);
        if (!added) return services;

        services.AddSingleton(sp => new OrdersMockStore(new MockCatalog(LoadWarehouses(sp)), sp.GetService<TimeProvider>() ?? TimeProvider.System));
        Decorate<IProductLookupService>(services, (sp, inner) => new MockCatalogProductLookup(inner, sp.GetRequiredService<OrdersMockStore>(), sp.GetRequiredService<ICurrentUser>()));
        Decorate<IPartnerLookupService>(services, (_, inner) => new MockCatalogPartnerLookup(inner));
        return services;
    }

    private static bool TryAddMock<TContract, TMock>(IServiceCollection services, MockServiceRegistry registry)
        where TContract : class where TMock : class, TContract
    {
        if (services.Any(d => d.ServiceType == typeof(TContract))) return false;
        services.AddScoped<TContract, TMock>();
        registry.Add(typeof(TContract));
        return true;
    }

    private static void Decorate<T>(IServiceCollection services, Func<IServiceProvider, T, T> decorate) where T : class
    {
        var original = services.LastOrDefault(d => d.ServiceType == typeof(T));
        if (original is null) return;
        services.Remove(original);
        services.Add(ServiceDescriptor.Describe(typeof(T), sp => decorate(sp, (T)Create(sp, original)), original.Lifetime));
    }

    private static object Create(IServiceProvider sp, ServiceDescriptor d) =>
        d.ImplementationFactory?.Invoke(sp) ?? d.ImplementationInstance ?? ActivatorUtilities.CreateInstance(sp, d.ImplementationType!);

    /// <summary>The real seeded warehouses (ids differ per database); defaults when the database can't be read.</summary>
    private static IReadOnlyList<WarehouseRefDto> LoadWarehouses(IServiceProvider sp)
    {
        try
        {
            using var scope = sp.GetRequiredService<IServiceScopeFactory>().CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IStockFlowDbContext>();
            var rows = db.Warehouses.AsNoTracking().OrderBy(w => w.WarehouseId).Select(w => new WarehouseRefDto(w.WarehouseId, w.Code, w.Name)).ToList();
            return rows.Count > 0 ? rows : MockCatalog.DefaultWarehouses;
        }
        catch (Exception)
        {
            return MockCatalog.DefaultWarehouses;
        }
    }
}
