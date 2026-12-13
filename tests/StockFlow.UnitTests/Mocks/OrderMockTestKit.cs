using StockFlow.Application.Common;
using StockFlow.Application.Lookups;
using StockFlow.Application.Security;
using StockFlow.Application.Settings;
using StockFlow.Web.Mocks;

namespace StockFlow.UnitTests.Mocks;

/// <summary>A signed-in demo user with the role's default permissions and warehouses (MAIN=1, NORTH=2, SOUTH=3).</summary>
public sealed class FakeUser : ICurrentUser
{
    public FakeUser(string email, string fullName, string role, params int[] warehouses) : this(email, fullName, role, [], warehouses) { }

    public FakeUser(string email, string fullName, string role, string[] extraPermissions, params int[] warehouses)
    {
        UserName = email;
        FullName = fullName;
        Roles = [role];
        Permissions = StockFlow.Application.Security.Roles.Definitions.Single(r => r.Name == role).Permissions.Concat(extraPermissions).ToHashSet();
        HasAllWarehouses = StockFlow.Application.Security.Roles.AllWarehouseRoles.Contains(role);
        WarehouseIds = warehouses.ToHashSet();
    }

    public Guid? UserId { get; } = Guid.NewGuid();
    public string? UserName { get; }
    public string? FullName { get; }
    public bool IsAuthenticated => true;
    public IReadOnlyList<string> Roles { get; }
    public IReadOnlySet<string> Permissions { get; }
    public bool HasPermission(string permission) => Permissions.Contains(permission);
    public bool HasAllWarehouses { get; }
    public IReadOnlySet<int> WarehouseIds { get; }
    public bool CanAccessWarehouse(int warehouseId) => HasAllWarehouses || WarehouseIds.Contains(warehouseId);

    public static FakeUser Marcus => new(MockUsers.Marcus, "Marcus Lee", StockFlow.Application.Security.Roles.PurchaseManager, 1, 2);
    public static FakeUser Priya => new(MockUsers.Priya, "Priya Nair", StockFlow.Application.Security.Roles.InventoryManager);
    public static FakeUser Tom => new(MockUsers.Tom, "Tom Okafor", StockFlow.Application.Security.Roles.WarehouseManager, 1);
    public static FakeUser Aisha => new(MockUsers.Aisha, "Aisha Rahman", StockFlow.Application.Security.Roles.SalesManager, 1, 3);
    public static FakeUser Viewer => new(MockUsers.Victor, "Victor Hale", StockFlow.Application.Security.Roles.Viewer);
}

public sealed class FakeSettings(decimal threshold = 5000m, decimal tolerance = 0m) : ISettingsService
{
    public Task<CompanySettingDto> GetAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new CompanySettingDto("StockFlow", "USD", "UTC", threshold, 1000m, tolerance, 15m, false, new TimeOnly(7, 0), null, null, []));
}

/// <summary>Empty real lookups (no master data in the database), so the mock catalogue answers.</summary>
public sealed class EmptyProducts : IProductLookupService
{
    public Task<IReadOnlyList<ProductLookupDto>> SearchAsync(string? term, int? warehouseId = null, int take = 20, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ProductLookupDto>>([]);
    public Task<ProductLookupDto?> GetAsync(int productId, int? warehouseId = null, CancellationToken cancellationToken = default) =>
        Task.FromResult<ProductLookupDto?>(null);
}

public sealed class EmptyPartners : IPartnerLookupService
{
    public Task<IReadOnlyList<PartnerLookupDto>> SearchSuppliersAsync(string? term, int take = 20, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<PartnerLookupDto>>([]);
    public Task<IReadOnlyList<PartnerLookupDto>> SearchCustomersAsync(string? term, int take = 20, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<PartnerLookupDto>>([]);
    public Task<PartnerLookupDto?> GetSupplierAsync(int supplierId, CancellationToken cancellationToken = default) => Task.FromResult<PartnerLookupDto?>(null);
    public Task<PartnerLookupDto?> GetCustomerAsync(int customerId, CancellationToken cancellationToken = default) => Task.FromResult<PartnerLookupDto?>(null);
    public Task<CustomerShippingAddressDto?> GetCustomerShippingAddressAsync(int customerId, CancellationToken cancellationToken = default) => Task.FromResult<CustomerShippingAddressDto?>(null);
}

/// <summary>A fresh store (seeded) and factories for the four mocks acting as a given user.</summary>
public sealed class OrderMockTestKit
{
    public OrderMockTestKit(decimal tolerance = 0m)
    {
        Store = new OrdersMockStore(new MockCatalog(MockCatalog.DefaultWarehouses), new FixedTime(new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero)));
        Settings = new FakeSettings(tolerance: tolerance);
    }

    public OrdersMockStore Store { get; }
    public FakeSettings Settings { get; }

    public MockPurchaseOrderService Po(ICurrentUser user) => new(Store, user, Settings, new EmptyProducts(), new EmptyPartners());
    public MockGoodsReceiptService Grn(ICurrentUser user) => new(Store, user, Settings, new EmptyProducts(), new EmptyPartners());
    public MockSalesOrderService So(ICurrentUser user) => new(Store, user, Settings, new EmptyProducts(), new EmptyPartners());
    public MockSalesDispatchService Dsp(ICurrentUser user) => new(Store, user, Settings, new EmptyProducts(), new EmptyPartners());

    public int PoId(string number) => Store.PurchaseOrders.Single(p => p.PoNumber == number).PurchaseOrderId;
    public int SoId(string number) => Store.SalesOrders.Single(s => s.SoNumber == number).SalesOrderId;
    public int GrnId(string number) => Store.Receipts.Single(r => r.GrnNumber == number).GoodsReceiptId;
    public int DspId(string number) => Store.Dispatches.Single(d => d.DispatchNumber == number).SalesDispatchId;
}

public sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
