using System.Reflection;
using StockFlow.Application.Common;
using StockFlow.Web.Services;
using StockFlow.Application.Lookups;
using StockFlow.Application.Settings;
using StockFlow.Domain.Common;

namespace StockFlow.Web.Mocks;

/// <summary>
/// Shared plumbing of the order mocks: the signed-in user (permissions and warehouse scope from the real
/// ICurrentUser), settings, row-version and idempotency checks, in-memory paging/sorting, and resolving real master
/// data used on a document. Rules mirror what the real services will do; errors are the real AppException codes.
/// </summary>
public abstract class MockServiceBase(OrdersMockStore store, ICurrentUser user, ISettingsService settings,
    IProductLookupService products, IPartnerLookupService partners)
{
    protected OrdersMockStore Store { get; } = store;
    protected ICurrentUser User { get; } = user;

    protected Guid Me => MockUsers.Current(User);

    protected void Require(string permission)
    {
        if (!User.IsAuthenticated) throw AppException.Unauthenticated();
        if (!User.HasPermission(permission)) throw AppException.Forbidden(permission);
    }

    /// <summary>Out of scope reads as not found (spec: 404, never 403).</summary>
    protected void RequireScope(int warehouseId)
    {
        if (!User.CanAccessWarehouse(warehouseId)) throw AppException.NotFound();
    }

    protected static void CheckVersion(VersionedEntity entity, byte[]? rowVersion)
    {
        if (rowVersion is null || !rowVersion.AsSpan().SequenceEqual(entity.RowVersion)) throw AppException.VersionConflict();
    }

    /// <summary>
    /// Idempotency (05-api): same key + same operation and document → replay (returns true: skip the change and return
    /// the current document); same key used for something else → 422 idempotency_mismatch.
    /// </summary>
    protected bool IsReplay(Guid key, string operation, int id)
    {
        if (key == Guid.Empty) throw AppException.Validation("idempotencyKey", "Idempotency-Key is required.");
        if (!Store.IdempotencyKeys.TryGetValue(key, out var seen)) return false;
        if (seen.Operation == operation && seen.Id == id) return true;
        throw AppException.IdempotencyMismatch();
    }

    protected void RememberKey(Guid key, string operation, int id) => Store.IdempotencyKeys[key] = (operation, id);

    protected async Task<CompanySettingDto> SettingsAsync(CancellationToken ct)
    {
        try
        {
            return await settings.GetAsync(ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return new CompanySettingDto("StockFlow", "USD", "UTC", OrdersMockStore.SeedApprovalThreshold, 1000m, 0m, 0m, false,
                new TimeOnly(7, 0), null, null, []);
        }
    }

    /// <summary>Makes real products used on a request known to the store (mock catalogue products are always known).</summary>
    protected async Task ResolveProductsAsync(IEnumerable<int> productIds, CancellationToken ct)
    {
        foreach (var id in productIds.Distinct())
        {
            lock (Store.Gate) if (Store.Products.ContainsKey(id)) continue;
            ProductLookupDto? p = null;
            try { p = await products.GetAsync(id, null, ct); } catch (DomainException) { }
            if (p is null) continue;
            lock (Store.Gate)
                Store.Products[id] = new MockProduct(id, p.Sku, p.Name, p.UnitCode, p.AllowsDecimal, p.DefaultPurchasePrice ?? 0, p.DefaultSalesPrice ?? 0);
        }
    }

    protected async Task ResolveSupplierAsync(int? id, CancellationToken ct)
    {
        if (id is not { } sid) return;
        lock (Store.Gate) if (Store.Suppliers.ContainsKey(sid)) return;
        PartnerLookupDto? s = null;
        try { s = await partners.GetSupplierAsync(sid, ct); } catch (DomainException) { }
        if (s is null) return;
        lock (Store.Gate) Store.Suppliers[sid] = new MockPartner(sid, s.Code, s.Name, s.ContactPerson, s.Email, s.Phone);
    }

    protected async Task<StockFlow.Application.Sales.Contracts.ShippingAddressDto?> ResolveCustomerAsync(int? id, CancellationToken ct)
    {
        if (id is not { } cid) return null;
        lock (Store.Gate)
            if (Store.Customers.TryGetValue(cid, out var known)) return known.Address;
        PartnerLookupDto? c = null;
        CustomerShippingAddressDto? a = null;
        try
        {
            c = await partners.GetCustomerAsync(cid, ct);
            if (c is not null) a = await partners.GetCustomerShippingAddressAsync(cid, ct);
        }
        catch (DomainException) { }
        if (c is null) return null;
        var address = a is null ? null : new StockFlow.Application.Sales.Contracts.ShippingAddressDto
        {
            AddressLine1 = a.AddressLine1, AddressLine2 = a.AddressLine2, City = a.City, Region = a.Region, PostalCode = a.PostalCode, Country = a.Country,
        };
        lock (Store.Gate) Store.Customers[cid] = new MockPartner(cid, c.Code, c.Name, c.ContactPerson, c.Email, c.Phone, address);
        return address;
    }

    /// <summary>Quantity rules of BR-GEN-07 for a line field.</summary>
    protected static void ValidateQuantity(List<FieldError> errors, string field, decimal quantity, bool allowsDecimal, bool allowZero = false)
    {
        if (quantity < 0 || (quantity == 0 && !allowZero)) errors.Add(new(ErrorCodes.ValidationFailed, field, "Must be greater than 0."));
        else if (decimal.Round(quantity, 4) != quantity) errors.Add(new(ErrorCodes.ValidationFailed, field, "At most 4 decimals."));
        else if (!allowsDecimal && decimal.Truncate(quantity) != quantity) errors.Add(new(ErrorCodes.ValidationFailed, field, "Whole numbers only for this unit."));
    }

    protected static void MaxLength(List<FieldError> errors, string field, string? value, int max)
    {
        if (value is not null && value.Trim().Length > max) errors.Add(new(ErrorCodes.ValidationFailed, field, $"At most {max} characters."));
    }

    protected static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    protected static void ThrowIfAny(List<FieldError> errors)
    {
        if (errors.Count > 0) throw AppException.Validation(errors);
    }

    /// <summary>In-memory page: sort by a DTO property name ("Name" or "-Name", case-insensitive), then skip/take.</summary>
    protected static PagedResult<T> Page<T>(IEnumerable<T> rows, PageRequest page, Func<IEnumerable<T>, IOrderedEnumerable<T>> defaultSort)
    {
        var list = rows.ToList();
        IEnumerable<T> sorted = defaultSort(list);
        if (!string.IsNullOrWhiteSpace(page.Sort))
        {
            var desc = page.Sort.StartsWith('-');
            var name = page.Sort.TrimStart('-', '+');
            var prop = typeof(T).GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (prop is not null)
                sorted = desc ? list.OrderByDescending(x => prop.GetValue(x)) : list.OrderBy(x => prop.GetValue(x));
        }
        var items = sorted.Skip(page.Skip).Take(page.SafePageSize).ToList();
        return new PagedResult<T>(items, page.SafePage, page.SafePageSize, list.Count);
    }

    protected static bool Matches(string? term, params string?[] values) =>
        term is null || values.Any(v => v?.Contains(term, StringComparison.OrdinalIgnoreCase) == true);

    protected static bool InRange(DateOnly date, DateOnly? from, DateOnly? to) =>
        (from is null || date >= from) && (to is null || date <= to);

    protected static string LinesSummary(IReadOnlyList<(string Sku, decimal Qty)> lines) =>
        lines.Count == 1 ? $"{lines[0].Sku} × {Fmt.Qty(lines[0].Qty)}" : $"{lines.Count} lines · {Fmt.Qty(lines.Sum(l => l.Qty))} units";

    protected static decimal Percent(decimal part, decimal whole) => whole <= 0 ? 0 : Math.Round(Math.Min(100m, part / whole * 100m), 0, MidpointRounding.AwayFromZero);
}
