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

public interface ISupplierService
{
    Task<PagedResult<SupplierListItemDto>> ListAsync(PartnerFilter filter, PageRequest page, CancellationToken cancellationToken = default);
    Task<SupplierDto> GetAsync(int id, CancellationToken cancellationToken = default);
    Task<SupplierDto> CreateAsync(SupplierSaveRequest request, CancellationToken cancellationToken = default);
    Task<SupplierDto> UpdateAsync(int id, SupplierSaveRequest request, CancellationToken cancellationToken = default);
    Task<SupplierDto> ActivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default);
    Task<SupplierDto> DeactivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default);
    Task<DeactivationCheckDto> CheckDeactivationAsync(int id, CancellationToken cancellationToken = default);
    /// <summary>GET /suppliers/{id}/purchase-orders: the supplier's POs in the user's scope (PurchaseOrders.View), newest first.</summary>
    Task<PagedResult<PartnerOrderListItemDto>> GetPurchaseOrdersAsync(int id, PageRequest page, CancellationToken cancellationToken = default);
    Task<ExportFile> ExportAsync(PartnerFilter filter, string? search, ExportFormat format, CancellationToken cancellationToken = default);
}

public sealed class SupplierService(IStockFlowDbContext db, ICurrentUser user, IAuthorizationGuard guard, IAuditWriter audit, IBusinessClock clock)
    : ISupplierService
{
    public const string EntityType = "Supplier";

    public async Task<PagedResult<SupplierListItemDto>> ListAsync(PartnerFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        return await Query(filter, page.SearchTerm).ToPagedResultAsync(page, "name", cancellationToken);
    }

    public async Task<SupplierDto> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        var showOrders = user.HasPermission(Permissions.PurchaseOrdersView);
        var openPos = db.PurchaseOrders.AsNoTracking().Where(p => OpenStatuses.PurchaseOrders.Contains(p.Status)).InScope(user, p => p.WarehouseId);
        var dto = await db.Suppliers.AsNoTracking().Where(s => s.SupplierId == id).Select(s => new SupplierDto
        {
            SupplierId = s.SupplierId,
            Code = s.Code,
            Name = s.Name,
            ContactPerson = s.ContactPerson,
            Phone = s.Phone,
            Email = s.Email,
            AddressLine1 = s.AddressLine1,
            AddressLine2 = s.AddressLine2,
            City = s.City,
            Region = s.Region,
            PostalCode = s.PostalCode,
            Country = s.Country,
            TaxIdentifier = s.TaxIdentifier,
            IsActive = s.IsActive,
            OpenPurchaseOrders = showOrders ? openPos.Count(p => p.SupplierId == s.SupplierId) : null,
            RowVersion = s.RowVersion,
        }).FirstOrNotFoundAsync(cancellationToken);
        return dto with { AllowedActions = MasterDataActions.For(user, Permissions.SuppliersManage, dto.IsActive) };
    }

    public async Task<SupplierDto> CreateAsync(SupplierSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SuppliersManage);
        var code = MasterDataRules.NormalizeCode(request.Code);
        ValidateFields(request, code).ThrowIfAny();
        await EnsureUniqueAsync(null, code, cancellationToken);
        var supplier = new Supplier { IsActive = true };
        Apply(supplier, request, code);
        var id = await db.ExecuteInTransactionAsync(async ct =>
        {
            db.Suppliers.Add(supplier);
            var changes = AuditWriter.ChangesOf(db.Entry(supplier));
            changes.Remove(nameof(Supplier.SupplierId));
            await db.SaveChangesAsync(ct);
            audit.Write(AuditActions.Create, EntityType, supplier.SupplierId.ToString(), $"Supplier {supplier.Code} created", changes);
            await db.SaveChangesAsync(ct);
            return supplier.SupplierId;
        }, cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<SupplierDto> UpdateAsync(int id, SupplierSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SuppliersManage);
        var supplier = await db.Suppliers.Where(s => s.SupplierId == id).FirstOrNotFoundAsync(cancellationToken);
        db.SetOriginalRowVersion(supplier, request.RowVersion);
        var code = MasterDataRules.NormalizeCode(request.Code);
        ValidateFields(request, code).ThrowIfAny();
        await EnsureUniqueAsync(id, code, cancellationToken);
        Apply(supplier, request, code);
        audit.WriteUpdate(supplier, EntityType, id.ToString(), $"Supplier {supplier.Code} updated");
        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<SupplierDto> ActivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SuppliersManage);
        var supplier = await db.Suppliers.Where(s => s.SupplierId == id).FirstOrNotFoundAsync(cancellationToken);
        db.SetOriginalRowVersion(supplier, rowVersion);
        if (!supplier.IsActive)
        {
            supplier.IsActive = true;
            audit.Write(AuditActions.Activate, EntityType, id.ToString(), $"Supplier {supplier.Code} activated",
                new Dictionary<string, FieldChange> { ["IsActive"] = new(false, true) });
            await db.SaveChangesAsync(cancellationToken);
        }
        return await GetAsync(id, cancellationToken);
    }

    public async Task<SupplierDto> DeactivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.SuppliersManage);
        var supplier = await db.Suppliers.Where(s => s.SupplierId == id).FirstOrNotFoundAsync(cancellationToken);
        db.SetOriginalRowVersion(supplier, rowVersion);
        if (supplier.IsActive)
        {
            var blockers = await DeactivationChecks.ForSupplierAsync(db, id, cancellationToken);
            if (blockers.Count > 0) throw MasterDataRules.DeactivationBlocked($"Supplier {supplier.Code}", blockers);
            supplier.IsActive = false;
            audit.Write(AuditActions.Deactivate, EntityType, id.ToString(), $"Supplier {supplier.Code} deactivated",
                new Dictionary<string, FieldChange> { ["IsActive"] = new(true, false) });
            await db.SaveChangesAsync(cancellationToken);
        }
        return await GetAsync(id, cancellationToken);
    }

    public async Task<DeactivationCheckDto> CheckDeactivationAsync(int id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        _ = await db.Suppliers.AsNoTracking().Where(s => s.SupplierId == id).Select(s => s.SupplierId).FirstOrNotFoundAsync(cancellationToken);
        var blockers = await DeactivationChecks.ForSupplierAsync(db, id, cancellationToken);
        return new DeactivationCheckDto(blockers.Count == 0, blockers);
    }

    public async Task<PagedResult<PartnerOrderListItemDto>> GetPurchaseOrdersAsync(int id, PageRequest page, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.PurchaseOrdersView);
        _ = await db.Suppliers.AsNoTracking().Where(s => s.SupplierId == id).Select(s => s.SupplierId).FirstOrNotFoundAsync(cancellationToken);
        var query = db.PurchaseOrders.AsNoTracking().Where(p => p.SupplierId == id).InScope(user, p => p.WarehouseId);
        if (page.SearchTerm is { } s) query = query.Where(p => p.PoNumber.Contains(s));
        var result = await query.Select(p => new PartnerOrderListItemDto
        {
            Id = p.PurchaseOrderId,
            Number = p.PoNumber,
            OrderDate = p.OrderDate,
            DueDate = p.ExpectedDate,
            WarehouseName = p.Warehouse!.Name,
            StatusValue = (byte)p.Status,
            IsOpen = OpenStatuses.PurchaseOrders.Contains(p.Status),
            GrandTotal = p.GrandTotal,
        }).ToPagedResultAsync(page, "-orderDate,-number", cancellationToken);
        return result.Map(r => r with
        {
            Status = EnumDisplay.Label((PurchaseOrderStatus)r.StatusValue),
            Url = $"/purchase-orders/{r.Id}",
        });
    }

    public async Task<ExportFile> ExportAsync(PartnerFilter filter, string? search, ExportFormat format, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        guard.Require(Permissions.ReportsExport);
        var rows = await Query(filter, MasterDataRules.Clean(search)).OrderBy(s => s.Code).Take(TabularExport.MaxRows).ToListAsync(cancellationToken);
        return TabularExport.Build("suppliers", format,
        [
            new ExportColumn<SupplierListItemDto>("Code", s => s.Code),
            new("Name", s => s.Name),
            new("ContactPerson", s => s.ContactPerson),
            new("Phone", s => s.Phone),
            new("Email", s => s.Email),
            new("City", s => s.City),
            new("TaxIdentifier", s => s.TaxIdentifier),
            new("OpenPurchaseOrders", s => s.OpenPurchaseOrders),
            new("Status", s => s.Status),
        ], rows, clock.UtcNow, "Suppliers");
    }

    /// <summary>BR-MD-05: code required ≤ 20 (upper-cased, unique), name ≤ 200; optional fields within column lengths; email format.</summary>
    internal static ValidationBuilder ValidateFields(SupplierSaveRequest r, string code)
    {
        var v = new ValidationBuilder()
            .Required(code, "code", "Code", 20)
            .Required(r.Name, "name", "Name", 200)
            .MaxLength(r.ContactPerson, "contactPerson", "Contact person", 100)
            .MaxLength(r.Phone, "phone", "Phone", 30)
            .Email(MasterDataRules.Clean(r.Email), "email")
            .MaxLength(r.AddressLine1, "addressLine1", "Address line 1", 200)
            .MaxLength(r.AddressLine2, "addressLine2", "Address line 2", 200)
            .MaxLength(r.City, "city", "City", 100)
            .MaxLength(r.Region, "region", "Region", 100)
            .MaxLength(r.PostalCode, "postalCode", "Postal code", 20)
            .MaxLength(r.Country, "country", "Country", 100)
            .MaxLength(r.TaxIdentifier, "taxIdentifier", "Tax identifier", 50);
        return v;
    }

    private async Task EnsureUniqueAsync(int? id, string code, CancellationToken ct)
    {
        if (await db.Suppliers.AnyAsync(s => s.Code == code && (id == null || s.SupplierId != id), ct))
            throw AppException.Validation("code", $"Supplier code {code} is already used.");
    }

    private static void Apply(Supplier s, SupplierSaveRequest r, string code)
    {
        s.Code = code;
        s.Name = r.Name!.Trim();
        s.ContactPerson = MasterDataRules.Clean(r.ContactPerson);
        s.Phone = MasterDataRules.Clean(r.Phone);
        s.Email = MasterDataRules.Clean(r.Email);
        s.AddressLine1 = MasterDataRules.Clean(r.AddressLine1);
        s.AddressLine2 = MasterDataRules.Clean(r.AddressLine2);
        s.City = MasterDataRules.Clean(r.City);
        s.Region = MasterDataRules.Clean(r.Region);
        s.PostalCode = MasterDataRules.Clean(r.PostalCode);
        s.Country = MasterDataRules.Clean(r.Country);
        s.TaxIdentifier = MasterDataRules.Clean(r.TaxIdentifier);
    }

    private IQueryable<SupplierListItemDto> Query(PartnerFilter filter, string? search)
    {
        var q = db.Suppliers.AsNoTracking();
        q = filter.Status switch
        {
            ActiveFilter.Active => q.Where(s => s.IsActive),
            ActiveFilter.Inactive => q.Where(s => !s.IsActive),
            _ => q,
        };
        if (search is not null)
            q = q.Where(s => s.Code.Contains(search) || s.Name.Contains(search) || (s.ContactPerson != null && s.ContactPerson.Contains(search))
                             || (s.Email != null && s.Email.Contains(search)));
        var showOrders = user.HasPermission(Permissions.PurchaseOrdersView);
        var openPos = db.PurchaseOrders.AsNoTracking().Where(p => OpenStatuses.PurchaseOrders.Contains(p.Status)).InScope(user, p => p.WarehouseId);
        return q.Select(s => new SupplierListItemDto
        {
            SupplierId = s.SupplierId,
            Code = s.Code,
            Name = s.Name,
            ContactPerson = s.ContactPerson,
            Phone = s.Phone,
            Email = s.Email,
            City = s.City,
            TaxIdentifier = s.TaxIdentifier,
            OpenPurchaseOrders = showOrders ? openPos.Count(p => p.SupplierId == s.SupplierId) : null,
            IsActive = s.IsActive,
        });
    }
}
