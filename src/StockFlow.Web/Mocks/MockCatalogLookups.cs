using StockFlow.Application.Common;
using StockFlow.Application.Lookups;
using StockFlow.Application.Security;

namespace StockFlow.Web.Mocks;

/// <summary>
/// Sample-data fallback for the product picker while the database has no products: real results first; only when
/// the real lookup finds nothing (or the id is a sample id) the mock catalogue answers, with on hand / available from
/// the order mocks. Active only with UseMockServices; it never hides a real product.
/// </summary>
public sealed class MockCatalogProductLookup(IProductLookupService inner, OrdersMockStore store, ICurrentUser user) : IProductLookupService
{
    public async Task<IReadOnlyList<ProductLookupDto>> SearchAsync(string? term, int? warehouseId = null, int take = 20, CancellationToken cancellationToken = default)
    {
        var real = await inner.SearchAsync(term, warehouseId, take, cancellationToken);
        if (real.Count > 0) return real;
        var t = term?.Trim();
        return MockCatalog.Products
            .Where(p => p.IsActive)
            .Where(p => string.IsNullOrEmpty(t) || p.Sku.Contains(t, StringComparison.OrdinalIgnoreCase) || p.Name.Contains(t, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.Sku)
            .Take(Math.Clamp(take, 1, 50))
            .Select(p => ToDto(p, warehouseId))
            .ToList();
    }

    public async Task<ProductLookupDto?> GetAsync(int productId, int? warehouseId = null, CancellationToken cancellationToken = default)
    {
        if (MockCatalog.IsMockProduct(productId))
        {
            if (!user.HasPermission(Permissions.MasterDataView)) throw AppException.Forbidden(Permissions.MasterDataView);
            var p = MockCatalog.Product(productId);
            return p is { IsActive: true } ? ToDto(p, warehouseId) : null;
        }
        return await inner.GetAsync(productId, warehouseId, cancellationToken);
    }

    private ProductLookupDto ToDto(MockProduct p, int? warehouseId)
    {
        var showStock = warehouseId is { } w && user.HasPermission(Permissions.InventoryView) && user.CanAccessWarehouse(w);
        decimal? onHand = null, available = null;
        if (showStock)
            lock (store.Gate)
            {
                onHand = store.OnHandOf(p.Id, warehouseId!.Value);
                available = Math.Max(0, store.Available(p.Id, warehouseId.Value));
            }
        return new ProductLookupDto(p.Id, p.Sku, p.Name, null, 0, p.Unit, p.AllowsDecimal, p.PurchasePrice, p.SalesPrice, onHand, available);
    }
}

/// <summary>Sample-data fallback for supplier/customer pickers while the database has no partners (see <see cref="MockCatalogProductLookup"/>).</summary>
public sealed class MockCatalogPartnerLookup(IPartnerLookupService inner) : IPartnerLookupService
{
    public async Task<IReadOnlyList<PartnerLookupDto>> SearchSuppliersAsync(string? term, int take = 20, CancellationToken cancellationToken = default)
    {
        var real = await inner.SearchSuppliersAsync(term, take, cancellationToken);
        return real.Count > 0 ? real : Search(MockCatalog.Suppliers, term, take);
    }

    public async Task<IReadOnlyList<PartnerLookupDto>> SearchCustomersAsync(string? term, int take = 20, CancellationToken cancellationToken = default)
    {
        var real = await inner.SearchCustomersAsync(term, take, cancellationToken);
        return real.Count > 0 ? real : Search(MockCatalog.Customers, term, take);
    }

    public Task<PartnerLookupDto?> GetSupplierAsync(int supplierId, CancellationToken cancellationToken = default) =>
        MockCatalog.IsMockSupplier(supplierId)
            ? Task.FromResult(MockCatalog.Supplier(supplierId) is { } s ? MockCatalog.ToLookup(s) : null)
            : inner.GetSupplierAsync(supplierId, cancellationToken);

    public Task<PartnerLookupDto?> GetCustomerAsync(int customerId, CancellationToken cancellationToken = default) =>
        MockCatalog.IsMockCustomer(customerId)
            ? Task.FromResult(MockCatalog.Customer(customerId) is { } c ? MockCatalog.ToLookup(c) : null)
            : inner.GetCustomerAsync(customerId, cancellationToken);

    public Task<CustomerShippingAddressDto?> GetCustomerShippingAddressAsync(int customerId, CancellationToken cancellationToken = default)
    {
        if (!MockCatalog.IsMockCustomer(customerId)) return inner.GetCustomerShippingAddressAsync(customerId, cancellationToken);
        var a = MockCatalog.Customer(customerId)?.Address;
        return Task.FromResult(a is null ? null : new CustomerShippingAddressDto(a.AddressLine1, a.AddressLine2, a.City, a.Region, a.PostalCode, a.Country));
    }

    private static IReadOnlyList<PartnerLookupDto> Search(IEnumerable<MockPartner> partners, string? term, int take)
    {
        var t = term?.Trim();
        return partners
            .Where(p => string.IsNullOrEmpty(t) || p.Code.Contains(t, StringComparison.OrdinalIgnoreCase) || p.Name.Contains(t, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.Name)
            .Take(Math.Clamp(take, 1, 50))
            .Select(MockCatalog.ToLookup)
            .ToList();
    }
}
