using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Common;
using StockFlow.Application.Security;
using StockFlow.Application.Settings;
using StockFlow.Domain.Common;
using StockFlow.Web.Mocks.StockDocs;

namespace StockFlow.UnitTests.StockDocs;

/// <summary>Builds a fresh in-memory store (warehouse ids fall back to MAIN=1, NORTH=2, SOUTH=3) and demo users.</summary>
internal static class MockStockDocsFixture
{
    public const int Main = 1, North = 2, South = 3;

    public static MockStockDocsStore NewStore() =>
        new(new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>());

    public static TestUser Tom => new("warehouse@stockflow.local", "Tom Okafor", Roles.WarehouseManager, Main);
    public static TestUser Lena => new("warehouse2@stockflow.local", "Lena Brandt", Roles.WarehouseManager, North);
    public static TestUser Priya => new("inventory@stockflow.local", "Priya Nair", Roles.InventoryManager);
    public static TestUser Sam => new("sam.ortiz@stockflow.local", "Sam Ortiz", Roles.InventoryManager);
    public static TestUser Viewer => new("viewer@stockflow.local", "Victor Hale", Roles.Viewer);

    public static MockStockAdjustmentService Adjustments(MockStockDocsStore store, TestUser user) =>
        new(store, user, new TestClock(), new TestSettings());

    public static MockStockTransferService Transfers(MockStockDocsStore store, TestUser user) => new(store, user, new TestClock());

    public static void ThrowsCode(string code, Func<Task> act)
    {
        var ex = Assert.ThrowsAny<DomainException>(() => act().GetAwaiter().GetResult());
        Assert.Equal(code, ex.Code);
    }
}

internal sealed class TestUser : ICurrentUser
{
    private readonly HashSet<int> _warehouses;

    public TestUser(string email, string name, string role, params int[] warehouses)
    {
        UserName = email;
        FullName = name;
        Roles = [role];
        Permissions = Application.Security.Roles.Definitions.Single(r => r.Name == role).Permissions.ToHashSet();
        HasAllWarehouses = Application.Security.Roles.AllWarehouseRoles.Contains(role);
        _warehouses = [.. warehouses];
    }

    public Guid? UserId { get; } = Guid.NewGuid();
    public string? UserName { get; }
    public string? FullName { get; }
    public bool IsAuthenticated => true;
    public IReadOnlyList<string> Roles { get; }
    public IReadOnlySet<string> Permissions { get; }
    public bool HasPermission(string permission) => Permissions.Contains(permission);
    public bool HasAllWarehouses { get; }
    public IReadOnlySet<int> WarehouseIds => _warehouses;
    public bool CanAccessWarehouse(int warehouseId) => HasAllWarehouses || _warehouses.Contains(warehouseId);
}

internal sealed class TestClock : IBusinessClock
{
    public DateTime UtcNow => new(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc);
    public TimeZoneInfo TimeZone => TimeZoneInfo.Utc;
    public DateOnly Today => DateOnly.FromDateTime(UtcNow);
    public DateTime ToBusinessTime(DateTime utc) => utc;
    public DateOnly ToBusinessDate(DateTime utc) => DateOnly.FromDateTime(utc);
    public DateTime StartOfBusinessDayUtc(DateOnly date) => date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
}

internal sealed class TestSettings : ISettingsService
{
    public Task<CompanySettingDto> GetAsync(CancellationToken cancellationToken = default) => throw new InvalidOperationException("Not used.");
}
