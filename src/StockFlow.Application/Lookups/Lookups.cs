using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Common;
using StockFlow.Application.Security;

namespace StockFlow.Application.Lookups;

/// <summary>Product picker row. OnHand/Available are filled only when a warehouse is given, in scope, and the user has Inventory.View.</summary>
public sealed record ProductLookupDto(
    int ProductId, string Sku, string Name, string? Barcode, int UnitOfMeasureId, string UnitCode, bool AllowsDecimal,
    decimal? DefaultPurchasePrice, decimal? DefaultSalesPrice, decimal? OnHand, decimal? Available);

public sealed record PartnerLookupDto(int Id, string Code, string Name, string? ContactPerson, string? Email, string? Phone);

public sealed record CustomerShippingAddressDto(string? AddressLine1, string? AddressLine2, string? City, string? Region, string? PostalCode, string? Country);

public sealed record WarehouseRefDto(int WarehouseId, string Code, string Name);

/// <summary>ProductPicker data: active products by SKU, name or barcode (MasterData.View).</summary>
public interface IProductLookupService
{
    Task<IReadOnlyList<ProductLookupDto>> SearchAsync(string? term, int? warehouseId = null, int take = 20, CancellationToken cancellationToken = default);
    Task<ProductLookupDto?> GetAsync(int productId, int? warehouseId = null, CancellationToken cancellationToken = default);
}

/// <summary>PartnerPicker data: active suppliers/customers by code or name (MasterData.View).</summary>
public interface IPartnerLookupService
{
    Task<IReadOnlyList<PartnerLookupDto>> SearchSuppliersAsync(string? term, int take = 20, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PartnerLookupDto>> SearchCustomersAsync(string? term, int take = 20, CancellationToken cancellationToken = default);
    Task<PartnerLookupDto?> GetSupplierAsync(int supplierId, CancellationToken cancellationToken = default);
    Task<PartnerLookupDto?> GetCustomerAsync(int customerId, CancellationToken cancellationToken = default);
    Task<CustomerShippingAddressDto?> GetCustomerShippingAddressAsync(int customerId, CancellationToken cancellationToken = default);
}

/// <summary>WarehouseSelect data: active warehouses in the user's scope.</summary>
public interface IWarehouseLookupService
{
    Task<IReadOnlyList<WarehouseRefDto>> GetActiveInScopeAsync(CancellationToken cancellationToken = default);
}

public sealed class ProductLookupService(IStockFlowDbContext db, ICurrentUser user, IAuthorizationGuard guard) : IProductLookupService
{
    public async Task<IReadOnlyList<ProductLookupDto>> SearchAsync(string? term, int? warehouseId = null, int take = 20, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        var query = db.Products.AsNoTracking().Where(p => p.IsActive);
        if (!string.IsNullOrWhiteSpace(term))
        {
            var t = term.Trim();
            query = query.Where(p => p.Sku.Contains(t) || p.Name.Contains(t) || p.Barcode == t);
        }
        var rows = await Project(query.OrderBy(p => p.Sku).Take(Math.Clamp(take, 1, 50)), warehouseId).ToListAsync(cancellationToken);
        return rows;
    }

    public async Task<ProductLookupDto?> GetAsync(int productId, int? warehouseId = null, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        return await Project(db.Products.AsNoTracking().Where(p => p.ProductId == productId && p.IsActive), warehouseId)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private IQueryable<ProductLookupDto> Project(IQueryable<Domain.Catalog.Product> query, int? warehouseId)
    {
        var showStock = warehouseId is { } w && user.HasPermission(Permissions.InventoryView) && user.CanAccessWarehouse(w);
        var wid = warehouseId ?? 0;
        return query.Select(p => new ProductLookupDto(
            p.ProductId, p.Sku, p.Name, p.Barcode, p.UnitOfMeasureId, p.UnitOfMeasure!.Code, p.UnitOfMeasure.AllowsDecimal,
            p.DefaultPurchasePrice, p.DefaultSalesPrice,
            showStock ? db.InventoryBalances.Where(b => b.ProductId == p.ProductId && b.WarehouseId == wid).Select(b => (decimal?)b.QuantityOnHand).FirstOrDefault() ?? 0m : null,
            showStock ? db.InventoryBalances.Where(b => b.ProductId == p.ProductId && b.WarehouseId == wid).Select(b => (decimal?)(b.QuantityOnHand - b.QuantityReserved)).FirstOrDefault() ?? 0m : null));
    }
}

public sealed class PartnerLookupService(IStockFlowDbContext db, IAuthorizationGuard guard) : IPartnerLookupService
{
    public async Task<IReadOnlyList<PartnerLookupDto>> SearchSuppliersAsync(string? term, int take = 20, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        var q = db.Suppliers.AsNoTracking().Where(s => s.IsActive);
        if (!string.IsNullOrWhiteSpace(term)) { var t = term.Trim(); q = q.Where(s => s.Code.Contains(t) || s.Name.Contains(t)); }
        return await q.OrderBy(s => s.Name).Take(Math.Clamp(take, 1, 50))
            .Select(s => new PartnerLookupDto(s.SupplierId, s.Code, s.Name, s.ContactPerson, s.Email, s.Phone)).ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PartnerLookupDto>> SearchCustomersAsync(string? term, int take = 20, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        var q = db.Customers.AsNoTracking().Where(c => c.IsActive);
        if (!string.IsNullOrWhiteSpace(term)) { var t = term.Trim(); q = q.Where(c => c.Code.Contains(t) || c.Name.Contains(t)); }
        return await q.OrderBy(c => c.Name).Take(Math.Clamp(take, 1, 50))
            .Select(c => new PartnerLookupDto(c.CustomerId, c.Code, c.Name, c.ContactPerson, c.Email, c.Phone)).ToListAsync(cancellationToken);
    }

    public async Task<PartnerLookupDto?> GetSupplierAsync(int supplierId, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        return await db.Suppliers.AsNoTracking().Where(s => s.SupplierId == supplierId && s.IsActive)
            .Select(s => new PartnerLookupDto(s.SupplierId, s.Code, s.Name, s.ContactPerson, s.Email, s.Phone)).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<PartnerLookupDto?> GetCustomerAsync(int customerId, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        return await db.Customers.AsNoTracking().Where(c => c.CustomerId == customerId && c.IsActive)
            .Select(c => new PartnerLookupDto(c.CustomerId, c.Code, c.Name, c.ContactPerson, c.Email, c.Phone)).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<CustomerShippingAddressDto?> GetCustomerShippingAddressAsync(int customerId, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        return await db.Customers.AsNoTracking().Where(c => c.CustomerId == customerId)
            .Select(c => new CustomerShippingAddressDto(c.ShippingAddressLine1, c.ShippingAddressLine2, c.ShippingCity, c.ShippingRegion, c.ShippingPostalCode, c.ShippingCountry))
            .FirstOrDefaultAsync(cancellationToken);
    }
}

public sealed class WarehouseLookupService(IStockFlowDbContext db, ICurrentUser user) : IWarehouseLookupService
{
    public async Task<IReadOnlyList<WarehouseRefDto>> GetActiveInScopeAsync(CancellationToken cancellationToken = default)
    {
        if (!user.IsAuthenticated) throw AppException.Unauthenticated();
        return await db.Warehouses.AsNoTracking().Where(w => w.IsActive).InScope(user, w => w.WarehouseId)
            .OrderBy(w => w.Name).Select(w => new WarehouseRefDto(w.WarehouseId, w.Code, w.Name)).ToListAsync(cancellationToken);
    }
}
