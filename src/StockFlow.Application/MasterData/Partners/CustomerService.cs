using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Exports;
using StockFlow.Application.Security;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Catalog;
using StockFlow.Domain.Enums;

namespace StockFlow.Application.MasterData.Partners;

public interface ICustomerService
{
    Task<PagedResult<CustomerListItemDto>> ListAsync(PartnerFilter filter, PageRequest page, CancellationToken cancellationToken = default);
    Task<CustomerDto> GetAsync(int id, CancellationToken cancellationToken = default);
    Task<CustomerDto> CreateAsync(CustomerSaveRequest request, CancellationToken cancellationToken = default);
    Task<CustomerDto> UpdateAsync(int id, CustomerSaveRequest request, CancellationToken cancellationToken = default);
    Task<CustomerDto> ActivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default);
    Task<CustomerDto> DeactivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default);
    Task<DeactivationCheckDto> CheckDeactivationAsync(int id, CancellationToken cancellationToken = default);
    /// <summary>GET /customers/{id}/sales-orders: the customer's SOs in the user's scope (SalesOrders.View), newest first.</summary>
    Task<PagedResult<PartnerOrderListItemDto>> GetSalesOrdersAsync(int id, PageRequest page, CancellationToken cancellationToken = default);
    Task<ExportFile> ExportAsync(PartnerFilter filter, string? search, ExportFormat format, CancellationToken cancellationToken = default);
}

public sealed class CustomerService(IStockFlowDbContext db, ICurrentUser user, IAuthorizationGuard guard, IAuditWriter audit, IBusinessClock clock)
    : ICustomerService
{
    public const string EntityType = "Customer";

    public async Task<PagedResult<CustomerListItemDto>> ListAsync(PartnerFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        return await Query(filter, page.SearchTerm).ToPagedResultAsync(page, "name", cancellationToken);
    }

    public async Task<CustomerDto> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        var showOrders = user.HasPermission(Permissions.SalesOrdersView);
        var openSos = db.SalesOrders.AsNoTracking().Where(s => OpenStatuses.SalesOrders.Contains(s.Status)).InScope(user, s => s.WarehouseId);
        var dto = await db.Customers.AsNoTracking().Where(c => c.CustomerId == id).Select(c => new CustomerDto
        {
            CustomerId = c.CustomerId,
            Code = c.Code,
            Name = c.Name,
            ContactPerson = c.ContactPerson,
            Phone = c.Phone,
            Email = c.Email,
            BillingAddressLine1 = c.BillingAddressLine1,
            BillingAddressLine2 = c.BillingAddressLine2,
            BillingCity = c.BillingCity,
            BillingRegion = c.BillingRegion,
            BillingPostalCode = c.BillingPostalCode,
            BillingCountry = c.BillingCountry,
            ShippingAddressLine1 = c.ShippingAddressLine1,
            ShippingAddressLine2 = c.ShippingAddressLine2,
            ShippingCity = c.ShippingCity,
            ShippingRegion = c.ShippingRegion,
            ShippingPostalCode = c.ShippingPostalCode,
            ShippingCountry = c.ShippingCountry,
            IsActive = c.IsActive,
            OpenSalesOrders = showOrders ? openSos.Count(s => s.CustomerId == c.CustomerId) : null,
            RowVersion = c.RowVersion,
        }).FirstOrNotFoundAsync(cancellationToken);
        return dto with { AllowedActions = MasterDataActions.For(user, Permissions.CustomersManage, dto.IsActive) };
    }

    public async Task<CustomerDto> CreateAsync(CustomerSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.CustomersManage);
        var code = MasterDataRules.NormalizeCode(request.Code);
        ValidateFields(request, code).ThrowIfAny();
        await EnsureUniqueAsync(null, code, cancellationToken);
        var customer = new Customer { IsActive = true };
        Apply(customer, request, code);
        var id = await db.ExecuteInTransactionAsync(async ct =>
        {
            db.Customers.Add(customer);
            var changes = AuditWriter.ChangesOf(db.Entry(customer));
            changes.Remove(nameof(Customer.CustomerId));
            await db.SaveChangesAsync(ct);
            audit.Write(AuditActions.Create, EntityType, customer.CustomerId.ToString(), $"Customer {customer.Code} created", changes);
            await db.SaveChangesAsync(ct);
            return customer.CustomerId;
        }, cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<CustomerDto> UpdateAsync(int id, CustomerSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.CustomersManage);
        var customer = await db.Customers.Where(c => c.CustomerId == id).FirstOrNotFoundAsync(cancellationToken);
        db.SetOriginalRowVersion(customer, request.RowVersion);
        var code = MasterDataRules.NormalizeCode(request.Code);
        ValidateFields(request, code).ThrowIfAny();
        await EnsureUniqueAsync(id, code, cancellationToken);
        Apply(customer, request, code);
        audit.WriteUpdate(customer, EntityType, id.ToString(), $"Customer {customer.Code} updated");
        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<CustomerDto> ActivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.CustomersManage);
        var customer = await db.Customers.Where(c => c.CustomerId == id).FirstOrNotFoundAsync(cancellationToken);
        db.SetOriginalRowVersion(customer, rowVersion);
        if (!customer.IsActive)
        {
            customer.IsActive = true;
            audit.Write(AuditActions.Activate, EntityType, id.ToString(), $"Customer {customer.Code} activated",
                new Dictionary<string, FieldChange> { ["IsActive"] = new(false, true) });
            await db.SaveChangesAsync(cancellationToken);
        }
        return await GetAsync(id, cancellationToken);
    }

    public async Task<CustomerDto> DeactivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.CustomersManage);
        var customer = await db.Customers.Where(c => c.CustomerId == id).FirstOrNotFoundAsync(cancellationToken);
        db.SetOriginalRowVersion(customer, rowVersion);
        if (customer.IsActive)
        {
            var blockers = await DeactivationChecks.ForCustomerAsync(db, id, cancellationToken);
            if (blockers.Count > 0) throw MasterDataRules.DeactivationBlocked($"Customer {customer.Code}", blockers);
            customer.IsActive = false;
            audit.Write(AuditActions.Deactivate, EntityType, id.ToString(), $"Customer {customer.Code} deactivated",
                new Dictionary<string, FieldChange> { ["IsActive"] = new(true, false) });
            await db.SaveChangesAsync(cancellationToken);
        }
        return await GetAsync(id, cancellationToken);
    }

    public async Task<DeactivationCheckDto> CheckDeactivationAsync(int id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        _ = await db.Customers.AsNoTracking().Where(c => c.CustomerId == id).Select(c => c.CustomerId).FirstOrNotFoundAsync(cancellationToken);
        var blockers = await DeactivationChecks.ForCustomerAsync(db, id, cancellationToken);
        return new DeactivationCheckDto(blockers.Count == 0, blockers);
    }

    public async Task<PagedResult<PartnerOrderListItemDto>> GetSalesOrdersAsync(int id, PageRequest page, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SalesOrdersView);
        _ = await db.Customers.AsNoTracking().Where(c => c.CustomerId == id).Select(c => c.CustomerId).FirstOrNotFoundAsync(cancellationToken);
        var query = db.SalesOrders.AsNoTracking().Where(s => s.CustomerId == id).InScope(user, s => s.WarehouseId);
        if (page.SearchTerm is { } term) query = query.Where(s => s.SoNumber.Contains(term));
        var result = await query.Select(s => new PartnerOrderListItemDto
        {
            Id = s.SalesOrderId,
            Number = s.SoNumber,
            OrderDate = s.OrderDate,
            DueDate = s.RequestedDate,
            WarehouseName = s.Warehouse!.Name,
            StatusValue = (byte)s.Status,
            IsOpen = OpenStatuses.SalesOrders.Contains(s.Status),
            GrandTotal = s.GrandTotal,
        }).ToPagedResultAsync(page, "-orderDate,-number", cancellationToken);
        return result.Map(r => r with
        {
            Status = EnumDisplay.Label((SalesOrderStatus)r.StatusValue),
            Url = $"/sales-orders/{r.Id}",
        });
    }

    public async Task<ExportFile> ExportAsync(PartnerFilter filter, string? search, ExportFormat format, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        guard.Require(Permissions.ReportsExport);
        var rows = await Query(filter, MasterDataRules.Clean(search)).OrderBy(c => c.Code).Take(TabularExport.MaxRows).ToListAsync(cancellationToken);
        return TabularExport.Build("customers", format,
        [
            new ExportColumn<CustomerListItemDto>("Code", c => c.Code),
            new("Name", c => c.Name),
            new("ContactPerson", c => c.ContactPerson),
            new("Phone", c => c.Phone),
            new("Email", c => c.Email),
            new("BillingCity", c => c.BillingCity),
            new("OpenSalesOrders", c => c.OpenSalesOrders),
            new("Status", c => c.Status),
        ], rows, clock.UtcNow, "Customers");
    }

    /// <summary>BR-MD-05: code required ≤ 20 (upper-cased, unique), name ≤ 200; addresses within column lengths; email format.</summary>
    internal static ValidationBuilder ValidateFields(CustomerSaveRequest r, string code)
    {
        var v = new ValidationBuilder()
            .Required(code, "code", "Code", 20)
            .Required(r.Name, "name", "Name", 200)
            .MaxLength(r.ContactPerson, "contactPerson", "Contact person", 100)
            .MaxLength(r.Phone, "phone", "Phone", 30)
            .Email(MasterDataRules.Clean(r.Email), "email");
        Address(v, "billing", "Billing", r.BillingAddressLine1, r.BillingAddressLine2, r.BillingCity, r.BillingRegion, r.BillingPostalCode, r.BillingCountry);
        if (!r.ShippingSameAsBilling)
            Address(v, "shipping", "Shipping", r.ShippingAddressLine1, r.ShippingAddressLine2, r.ShippingCity, r.ShippingRegion, r.ShippingPostalCode, r.ShippingCountry);
        return v;
    }

    private static void Address(ValidationBuilder v, string prefix, string label, string? line1, string? line2, string? city, string? region, string? postal, string? country)
    {
        v.MaxLength(line1, prefix + "AddressLine1", $"{label} address line 1", 200)
         .MaxLength(line2, prefix + "AddressLine2", $"{label} address line 2", 200)
         .MaxLength(city, prefix + "City", $"{label} city", 100)
         .MaxLength(region, prefix + "Region", $"{label} region", 100)
         .MaxLength(postal, prefix + "PostalCode", $"{label} postal code", 20)
         .MaxLength(country, prefix + "Country", $"{label} country", 100);
    }

    private async Task EnsureUniqueAsync(int? id, string code, CancellationToken ct)
    {
        if (await db.Customers.AnyAsync(c => c.Code == code && (id == null || c.CustomerId != id), ct))
            throw AppException.Validation("code", $"Customer code {code} is already used.");
    }

    private static void Apply(Customer c, CustomerSaveRequest r, string code)
    {
        c.Code = code;
        c.Name = r.Name!.Trim();
        c.ContactPerson = MasterDataRules.Clean(r.ContactPerson);
        c.Phone = MasterDataRules.Clean(r.Phone);
        c.Email = MasterDataRules.Clean(r.Email);
        c.BillingAddressLine1 = MasterDataRules.Clean(r.BillingAddressLine1);
        c.BillingAddressLine2 = MasterDataRules.Clean(r.BillingAddressLine2);
        c.BillingCity = MasterDataRules.Clean(r.BillingCity);
        c.BillingRegion = MasterDataRules.Clean(r.BillingRegion);
        c.BillingPostalCode = MasterDataRules.Clean(r.BillingPostalCode);
        c.BillingCountry = MasterDataRules.Clean(r.BillingCountry);
        var same = r.ShippingSameAsBilling;
        c.ShippingAddressLine1 = same ? c.BillingAddressLine1 : MasterDataRules.Clean(r.ShippingAddressLine1);
        c.ShippingAddressLine2 = same ? c.BillingAddressLine2 : MasterDataRules.Clean(r.ShippingAddressLine2);
        c.ShippingCity = same ? c.BillingCity : MasterDataRules.Clean(r.ShippingCity);
        c.ShippingRegion = same ? c.BillingRegion : MasterDataRules.Clean(r.ShippingRegion);
        c.ShippingPostalCode = same ? c.BillingPostalCode : MasterDataRules.Clean(r.ShippingPostalCode);
        c.ShippingCountry = same ? c.BillingCountry : MasterDataRules.Clean(r.ShippingCountry);
    }

    private IQueryable<CustomerListItemDto> Query(PartnerFilter filter, string? search)
    {
        var q = db.Customers.AsNoTracking();
        q = filter.Status switch
        {
            ActiveFilter.Active => q.Where(c => c.IsActive),
            ActiveFilter.Inactive => q.Where(c => !c.IsActive),
            _ => q,
        };
        if (search is not null)
            q = q.Where(c => c.Code.Contains(search) || c.Name.Contains(search) || (c.ContactPerson != null && c.ContactPerson.Contains(search))
                             || (c.Email != null && c.Email.Contains(search)));
        var showOrders = user.HasPermission(Permissions.SalesOrdersView);
        var openSos = db.SalesOrders.AsNoTracking().Where(s => OpenStatuses.SalesOrders.Contains(s.Status)).InScope(user, s => s.WarehouseId);
        return q.Select(c => new CustomerListItemDto
        {
            CustomerId = c.CustomerId,
            Code = c.Code,
            Name = c.Name,
            ContactPerson = c.ContactPerson,
            Phone = c.Phone,
            Email = c.Email,
            BillingCity = c.BillingCity,
            OpenSalesOrders = showOrders ? openSos.Count(s => s.CustomerId == c.CustomerId) : null,
            IsActive = c.IsActive,
        });
    }
}
