using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Exports;
using StockFlow.Application.MasterData.Products;
using StockFlow.Application.Security;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Catalog;

namespace StockFlow.Application.MasterData.Warehouses;

/// <summary>Warehouse list row (S-13). StockValue only for warehouses in scope and with Inventory.View.</summary>
public sealed record WarehouseListItemDto
{
    public int WarehouseId { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string City { get; init; } = "";
    public string Country { get; init; } = "";
    public string? ContactPerson { get; init; }
    public string? Phone { get; init; }
    public string? Email { get; init; }
    public decimal? StockValue { get; init; }
    public bool IsActive { get; init; }
    public string Status => MasterDataRules.StatusLabel(IsActive);
}

public sealed record WarehouseFilter
{
    public ActiveFilter Status { get; init; } = ActiveFilter.All;
}

public sealed record WarehouseDto : IHasAllowedActions
{
    public int WarehouseId { get; init; }
    public string Code { get; init; } = "";
    public string Name { get; init; } = "";
    public string AddressLine1 { get; init; } = "";
    public string? AddressLine2 { get; init; }
    public string City { get; init; } = "";
    public string? Region { get; init; }
    public string? PostalCode { get; init; }
    public string Country { get; init; } = "";
    public string? ContactPerson { get; init; }
    public string? Phone { get; init; }
    public string? Email { get; init; }
    public bool IsActive { get; init; }
    public bool InScope { get; init; }
    public decimal? StockValue { get; init; }
    public byte[] RowVersion { get; init; } = [];
    public IReadOnlyList<string> AllowedActions { get; init; } = [];
    public string Status => MasterDataRules.StatusLabel(IsActive);
}

public sealed record WarehouseSaveRequest
{
    public string? Code { get; init; }
    public string? Name { get; init; }
    public string? AddressLine1 { get; init; }
    public string? AddressLine2 { get; init; }
    public string? City { get; init; }
    public string? Region { get; init; }
    public string? PostalCode { get; init; }
    public string? Country { get; init; }
    public string? ContactPerson { get; init; }
    public string? Phone { get; init; }
    public string? Email { get; init; }
    public byte[]? RowVersion { get; init; }
}

/// <summary>"Users with access" tab (S-14): assigned users plus users whose roles cover all warehouses.</summary>
public sealed record WarehouseUserDto(Guid UserId, string FullName, string Email, IReadOnlyList<string> Roles, string Access, bool IsActive);

public interface IWarehouseService
{
    Task<PagedResult<WarehouseListItemDto>> ListAsync(WarehouseFilter filter, PageRequest page, CancellationToken cancellationToken = default);
    Task<WarehouseDto> GetAsync(int id, CancellationToken cancellationToken = default);
    Task<WarehouseDto> CreateAsync(WarehouseSaveRequest request, CancellationToken cancellationToken = default);
    Task<WarehouseDto> UpdateAsync(int id, WarehouseSaveRequest request, CancellationToken cancellationToken = default);
    Task<WarehouseDto> ActivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default);
    Task<WarehouseDto> DeactivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default);
    Task<DeactivationCheckDto> CheckDeactivationAsync(int id, CancellationToken cancellationToken = default);
    Task<PagedResult<WarehouseStockRowDto>> GetStockAsync(int id, bool hideZero, PageRequest page, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WarehouseUserDto>> GetUsersWithAccessAsync(int id, CancellationToken cancellationToken = default);
    Task<ExportFile> ExportAsync(WarehouseFilter filter, string? search, ExportFormat format, CancellationToken cancellationToken = default);
}

public sealed class WarehouseService(
    IStockFlowDbContext db, ICurrentUser user, IAuthorizationGuard guard, IAuditWriter audit, IBusinessClock clock,
    IProductInventoryQueryService inventory) : IWarehouseService
{
    public const string EntityType = "Warehouse";

    public async Task<PagedResult<WarehouseListItemDto>> ListAsync(WarehouseFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        var result = await Query(filter, page.SearchTerm).ToPagedResultAsync(page, "code", cancellationToken);
        return result.Map(r => r with { StockValue = r.StockValue is { } v ? decimal.Round(v, 2, MidpointRounding.AwayFromZero) : null });
    }

    public async Task<WarehouseDto> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        var inScope = user.CanAccessWarehouse(id);
        var showStock = inScope && user.HasPermission(Permissions.InventoryView);
        var dto = await db.Warehouses.AsNoTracking().Where(w => w.WarehouseId == id).Select(w => new WarehouseDto
        {
            WarehouseId = w.WarehouseId,
            Code = w.Code,
            Name = w.Name,
            AddressLine1 = w.AddressLine1,
            AddressLine2 = w.AddressLine2,
            City = w.City,
            Region = w.Region,
            PostalCode = w.PostalCode,
            Country = w.Country,
            ContactPerson = w.ContactPerson,
            Phone = w.Phone,
            Email = w.Email,
            IsActive = w.IsActive,
            StockValue = showStock
                ? db.InventoryBalances.Where(b => b.WarehouseId == w.WarehouseId).Sum(b => (decimal?)(b.QuantityOnHand * b.Product!.AverageCost)) ?? 0m
                : null,
            RowVersion = w.RowVersion,
        }).FirstOrNotFoundAsync(cancellationToken);
        return dto with
        {
            InScope = inScope,
            StockValue = dto.StockValue is { } v ? decimal.Round(v, 2, MidpointRounding.AwayFromZero) : null,
            AllowedActions = MasterDataActions.For(user, Permissions.WarehousesManage, dto.IsActive),
        };
    }

    public async Task<WarehouseDto> CreateAsync(WarehouseSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.WarehousesManage);
        var code = MasterDataRules.NormalizeCode(request.Code);
        ValidateFields(request, code).ThrowIfAny();
        await EnsureUniqueAsync(null, code, cancellationToken);
        var warehouse = new Warehouse { IsActive = true };
        Apply(warehouse, request, code);
        var id = await db.ExecuteInTransactionAsync(async ct =>
        {
            db.Warehouses.Add(warehouse);
            var changes = AuditWriter.ChangesOf(db.Entry(warehouse));
            changes.Remove(nameof(Warehouse.WarehouseId));
            await db.SaveChangesAsync(ct);
            audit.Write(AuditActions.Create, EntityType, warehouse.WarehouseId.ToString(), $"Warehouse {warehouse.Code} created", changes);
            await db.SaveChangesAsync(ct);
            return warehouse.WarehouseId;
        }, cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<WarehouseDto> UpdateAsync(int id, WarehouseSaveRequest request, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.WarehousesManage);
        var warehouse = await db.Warehouses.Where(w => w.WarehouseId == id).FirstOrNotFoundAsync(cancellationToken);
        db.SetOriginalRowVersion(warehouse, request.RowVersion);
        var code = MasterDataRules.NormalizeCode(request.Code);
        ValidateFields(request, code).ThrowIfAny();
        await EnsureUniqueAsync(id, code, cancellationToken);
        Apply(warehouse, request, code);
        audit.WriteUpdate(warehouse, EntityType, id.ToString(), $"Warehouse {warehouse.Code} updated");
        await db.SaveChangesAsync(cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<WarehouseDto> ActivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.WarehousesManage);
        var warehouse = await db.Warehouses.Where(w => w.WarehouseId == id).FirstOrNotFoundAsync(cancellationToken);
        db.SetOriginalRowVersion(warehouse, rowVersion);
        if (!warehouse.IsActive)
        {
            warehouse.IsActive = true;
            audit.Write(AuditActions.Activate, EntityType, id.ToString(), $"Warehouse {warehouse.Code} activated",
                new Dictionary<string, FieldChange> { ["IsActive"] = new(false, true) });
            await db.SaveChangesAsync(cancellationToken);
        }
        return await GetAsync(id, cancellationToken);
    }

    public async Task<WarehouseDto> DeactivateAsync(int id, byte[]? rowVersion, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.WarehousesManage);
        var warehouse = await db.Warehouses.Where(w => w.WarehouseId == id).FirstOrNotFoundAsync(cancellationToken);
        db.SetOriginalRowVersion(warehouse, rowVersion);
        if (warehouse.IsActive)
        {
            var blockers = await DeactivationChecks.ForWarehouseAsync(db, id, cancellationToken);
            if (blockers.Count > 0) throw MasterDataRules.DeactivationBlocked($"Warehouse {warehouse.Code}", blockers);
            warehouse.IsActive = false;
            audit.Write(AuditActions.Deactivate, EntityType, id.ToString(), $"Warehouse {warehouse.Code} deactivated",
                new Dictionary<string, FieldChange> { ["IsActive"] = new(true, false) });
            await db.SaveChangesAsync(cancellationToken);
        }
        return await GetAsync(id, cancellationToken);
    }

    public async Task<DeactivationCheckDto> CheckDeactivationAsync(int id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        _ = await db.Warehouses.AsNoTracking().Where(w => w.WarehouseId == id).Select(w => w.WarehouseId).FirstOrNotFoundAsync(cancellationToken);
        var blockers = await DeactivationChecks.ForWarehouseAsync(db, id, cancellationToken);
        return new DeactivationCheckDto(blockers.Count == 0, blockers);
    }

    public Task<PagedResult<WarehouseStockRowDto>> GetStockAsync(int id, bool hideZero, PageRequest page, CancellationToken cancellationToken = default) =>
        inventory.GetWarehouseStockAsync(id, hideZero, page, cancellationToken);

    public async Task<IReadOnlyList<WarehouseUserDto>> GetUsersWithAccessAsync(int id, CancellationToken cancellationToken = default)
    {
        guard.RequireAny(Permissions.WarehousesManage, Permissions.UsersManage);
        _ = await db.Warehouses.AsNoTracking().Where(w => w.WarehouseId == id).Select(w => w.WarehouseId).FirstOrNotFoundAsync(cancellationToken);
        var allRoles = Roles.AllWarehouseRoles.ToList();
        var userRoles = await db.UserRoles.AsNoTracking()
            .Join(db.Roles.AsNoTracking(), ur => ur.RoleId, r => r.Id, (ur, r) => new { ur.UserId, RoleName = r.Name! })
            .ToListAsync(cancellationToken);
        var assigned = await db.UserWarehouseAccesses.AsNoTracking().Where(a => a.WarehouseId == id).Select(a => a.UserId).ToListAsync(cancellationToken);
        var rolesByUser = userRoles.GroupBy(r => r.UserId).ToDictionary(g => g.Key, g => g.Select(x => x.RoleName).OrderBy(x => x).ToList());
        var allWarehouseUsers = rolesByUser.Where(kv => kv.Value.Any(r => allRoles.Contains(r, StringComparer.OrdinalIgnoreCase))).Select(kv => kv.Key).ToHashSet();
        var ids = assigned.Union(allWarehouseUsers).ToList();
        var users = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.Email, u.IsActive }).ToListAsync(cancellationToken);
        return users.Select(u => new WarehouseUserDto(u.Id, u.FullName, u.Email ?? "",
                rolesByUser.TryGetValue(u.Id, out var r) ? r : [],
                allWarehouseUsers.Contains(u.Id) ? "All warehouses" : "Assigned", u.IsActive))
            .OrderBy(u => u.Access == "Assigned" ? 0 : 1).ThenBy(u => u.FullName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public async Task<ExportFile> ExportAsync(WarehouseFilter filter, string? search, ExportFormat format, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.MasterDataView);
        guard.Require(Permissions.ReportsExport);
        var rows = await Query(filter, MasterDataRules.Clean(search)).OrderBy(w => w.Code).Take(TabularExport.MaxRows).ToListAsync(cancellationToken);
        return TabularExport.Build("warehouses", format,
        [
            new ExportColumn<WarehouseListItemDto>("Code", w => w.Code),
            new("Name", w => w.Name),
            new("City", w => w.City),
            new("Country", w => w.Country),
            new("ContactPerson", w => w.ContactPerson),
            new("Phone", w => w.Phone),
            new("Email", w => w.Email),
            new("StockValue", w => w.StockValue is { } v ? decimal.Round(v, 2, MidpointRounding.AwayFromZero) : null, ExportValueKind.Money),
            new("Status", w => w.Status),
        ], rows, clock.UtcNow, "Warehouses");
    }

    /// <summary>S-14 / BR-MD-05: code 2–20 (upper-cased), name ≤ 100, address line 1 ≤ 200, city ≤ 100, country ≤ 100 required; optional lengths; email format.</summary>
    internal static ValidationBuilder ValidateFields(WarehouseSaveRequest r, string code)
    {
        var v = new ValidationBuilder();
        if (code.Length == 0) v.Add("code", "Code is required.");
        else if (code.Length is < 2 or > 20) v.Add("code", "Code must be 2 to 20 characters.");
        v.Required(r.Name, "name", "Name", 100)
         .Required(r.AddressLine1, "addressLine1", "Address line 1", 200)
         .MaxLength(r.AddressLine2, "addressLine2", "Address line 2", 200)
         .Required(r.City, "city", "City", 100)
         .MaxLength(r.Region, "region", "Region", 100)
         .MaxLength(r.PostalCode, "postalCode", "Postal code", 20)
         .Required(r.Country, "country", "Country", 100)
         .MaxLength(r.ContactPerson, "contactPerson", "Contact person", 100)
         .MaxLength(r.Phone, "phone", "Phone", 30)
         .Email(MasterDataRules.Clean(r.Email), "email");
        return v;
    }

    private async Task EnsureUniqueAsync(int? id, string code, CancellationToken ct)
    {
        if (await db.Warehouses.AnyAsync(w => w.Code == code && (id == null || w.WarehouseId != id), ct))
            throw AppException.Validation("code", $"Warehouse code {code} is already used.");
    }

    private static void Apply(Warehouse w, WarehouseSaveRequest r, string code)
    {
        w.Code = code;
        w.Name = r.Name!.Trim();
        w.AddressLine1 = r.AddressLine1!.Trim();
        w.AddressLine2 = MasterDataRules.Clean(r.AddressLine2);
        w.City = r.City!.Trim();
        w.Region = MasterDataRules.Clean(r.Region);
        w.PostalCode = MasterDataRules.Clean(r.PostalCode);
        w.Country = r.Country!.Trim();
        w.ContactPerson = MasterDataRules.Clean(r.ContactPerson);
        w.Phone = MasterDataRules.Clean(r.Phone);
        w.Email = MasterDataRules.Clean(r.Email);
    }

    private IQueryable<WarehouseListItemDto> Query(WarehouseFilter filter, string? search)
    {
        var q = db.Warehouses.AsNoTracking();
        q = filter.Status switch
        {
            ActiveFilter.Active => q.Where(w => w.IsActive),
            ActiveFilter.Inactive => q.Where(w => !w.IsActive),
            _ => q,
        };
        if (search is not null) q = q.Where(w => w.Code.Contains(search) || w.Name.Contains(search) || w.City.Contains(search));
        var showStock = user.HasPermission(Permissions.InventoryView);
        var all = user.HasAllWarehouses;
        var scope = user.WarehouseIds.ToList();
        return q.Select(w => new WarehouseListItemDto
        {
            WarehouseId = w.WarehouseId,
            Code = w.Code,
            Name = w.Name,
            City = w.City,
            Country = w.Country,
            ContactPerson = w.ContactPerson,
            Phone = w.Phone,
            Email = w.Email,
            StockValue = showStock && (all || scope.Contains(w.WarehouseId))
                ? db.InventoryBalances.Where(b => b.WarehouseId == w.WarehouseId).Sum(b => (decimal?)(b.QuantityOnHand * b.Product!.AverageCost)) ?? 0m
                : null,
            IsActive = w.IsActive,
        });
    }
}
