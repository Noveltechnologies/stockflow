using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Auditing;
using StockFlow.Application.Common;
using StockFlow.Application.Security;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Identity;

namespace StockFlow.Application.RoleAdmin;

public sealed record PermissionDto(string Name, string Area, string Description);

public sealed record PermissionAreaDto(string Area, IReadOnlyList<PermissionDto> Permissions);

public sealed record RoleDto(Guid Id, string Name, string? Description, bool AllWarehouses, int UserCount,
    IReadOnlyList<string> Permissions, byte[] RowVersion);

public sealed record RolePermissionsSaveRequest(IReadOnlyList<string> Permissions, byte[]? RowVersion = null);

/// <summary>One role's new permission set in a matrix save.</summary>
public sealed record RolePermissionsChange(Guid RoleId, IReadOnlyList<string> Permissions, byte[]? RowVersion = null);

public sealed record RolePermissionDiffDto(Guid RoleId, string RoleName, IReadOnlyList<string> Added, IReadOnlyList<string> Removed);

/// <summary>
/// Roles and permissions matrix (S-44, M2-02). Each change is audited with before/after; the access cache is
/// cleared so new rights apply at once. The System Administrator role always keeps Users.Manage and Roles.Manage.
/// </summary>
public interface IRoleAdminService
{
    Task<IReadOnlyList<RoleDto>> ListAsync(CancellationToken cancellationToken = default);
    Task<RoleDto> GetAsync(Guid id, CancellationToken cancellationToken = default);
    IReadOnlyList<PermissionAreaDto> GetPermissionCatalog();
    Task<RoleDto> UpdatePermissionsAsync(Guid id, RolePermissionsSaveRequest request, CancellationToken cancellationToken = default);

    /// <summary>The whole matrix in one transaction (S-44 has one Save).</summary>
    Task<IReadOnlyList<RolePermissionDiffDto>> UpdateManyAsync(IReadOnlyList<RolePermissionsChange> changes, CancellationToken cancellationToken = default);

    public const string AdministratorLockoutMessage = "The System Administrator role must keep Users.Manage and Roles.Manage.";
}

public sealed class RoleAdminService(
    IStockFlowDbContext db, IAuthorizationGuard guard, IAuditWriter audit, IUserAccessService access) : IRoleAdminService
{
    public static readonly IReadOnlyList<string> AdministratorKeeps = [Permissions.UsersManage, Permissions.RolesManage];

    public async Task<IReadOnlyList<RoleDto>> ListAsync(CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.RolesManage);
        var roles = await db.Roles.AsNoTracking().ToListAsync(cancellationToken);
        var grants = await db.RolePermissions.AsNoTracking().Select(p => new { p.RoleId, p.Permission }).ToListAsync(cancellationToken);
        var counts = await db.UserRoles.AsNoTracking().GroupBy(ur => ur.RoleId).Select(g => new { RoleId = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        var order = Security.Roles.Definitions.Select(d => d.Id).ToList();
        return roles
            .OrderBy(r => order.IndexOf(r.Id) is var i && i < 0 ? int.MaxValue : i).ThenBy(r => r.Name)
            .Select(r => ToDto(r.Id, r.Name!, r.Description, r.ConcurrencyStamp, counts.FirstOrDefault(c => c.RoleId == r.Id)?.Count ?? 0,
                grants.Where(g => g.RoleId == r.Id).Select(g => g.Permission)))
            .ToList();
    }

    public async Task<RoleDto> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.RolesManage);
        var role = await db.Roles.AsNoTracking().Where(r => r.Id == id).FirstOrNotFoundAsync(cancellationToken);
        var permissions = await db.RolePermissions.AsNoTracking().Where(p => p.RoleId == id).Select(p => p.Permission).ToListAsync(cancellationToken);
        var count = await db.UserRoles.CountAsync(ur => ur.RoleId == id, cancellationToken);
        return ToDto(role.Id, role.Name!, role.Description, role.ConcurrencyStamp, count, permissions);
    }

    public IReadOnlyList<PermissionAreaDto> GetPermissionCatalog() => PermissionCatalog.Areas;

    public async Task<RoleDto> UpdatePermissionsAsync(Guid id, RolePermissionsSaveRequest request, CancellationToken cancellationToken = default)
    {
        await UpdateManyAsync([new RolePermissionsChange(id, request.Permissions, request.RowVersion)], cancellationToken);
        return await GetAsync(id, cancellationToken);
    }

    public async Task<IReadOnlyList<RolePermissionDiffDto>> UpdateManyAsync(IReadOnlyList<RolePermissionsChange> changes, CancellationToken cancellationToken = default)
    {
        guard.Require(Permissions.RolesManage);
        var v = new ValidationBuilder();
        for (var i = 0; i < changes.Count; i++)
        {
            var unknown = (changes[i].Permissions ?? []).Where(p => !Permissions.IsKnown(p)).ToList();
            if (unknown.Count > 0) v.Add($"changes[{i}].permissions", $"Unknown permission: {string.Join(", ", unknown)}.");
            if (changes[i].RoleId == Security.Roles.SystemAdministratorId && AdministratorKeeps.Any(k => !(changes[i].Permissions ?? []).Contains(k)))
                v.Add($"changes[{i}].permissions", IRoleAdminService.AdministratorLockoutMessage);
        }
        v.ThrowIfAny();

        var diffs = await db.ExecuteInTransactionAsync(async ct =>
        {
            var result = new List<RolePermissionDiffDto>();
            foreach (var change in changes)
            {
                var role = await db.Roles.Where(r => r.Id == change.RoleId).FirstOrNotFoundAsync(ct);
                // System Administrator protection also applies by name (in case the role was recreated with another id).
                if (role.Name == Security.Roles.SystemAdministrator && AdministratorKeeps.Any(k => !change.Permissions.Contains(k)))
                    throw AppException.Validation("permissions", IRoleAdminService.AdministratorLockoutMessage);
                if (change.RowVersion is { Length: > 0 })
                {
                    var stamp = System.Text.Encoding.UTF8.GetString(change.RowVersion);
                    if (stamp != role.ConcurrencyStamp) throw AppException.VersionConflict();
                    db.Entry(role).Property(r => r.ConcurrencyStamp).OriginalValue = stamp;
                }
                var existing = await db.RolePermissions.Where(p => p.RoleId == role.Id).ToListAsync(ct);
                var wanted = change.Permissions.Distinct().ToHashSet(StringComparer.Ordinal);
                var removed = existing.Where(e => !wanted.Contains(e.Permission)).ToList();
                var added = wanted.Where(w => existing.All(e => e.Permission != w)).ToList();
                if (removed.Count == 0 && added.Count == 0) continue;
                var before = Ordered(existing.Select(e => e.Permission));
                foreach (var r in removed) db.RolePermissions.Remove(r);
                foreach (var a in added) db.RolePermissions.Add(new RolePermission { RoleId = role.Id, Permission = a });
                role.ConcurrencyStamp = Guid.NewGuid().ToString();
                var after = Ordered(wanted);
                audit.Write(AuditActions.PermissionChange, "ApplicationRole", role.Id.ToString(), $"Permissions of {role.Name} changed",
                    new Dictionary<string, FieldChange>
                    {
                        ["Permissions"] = new(string.Join(", ", before), string.Join(", ", after)),
                        ["Added"] = new(null, string.Join(", ", Ordered(added))),
                        ["Removed"] = new(null, string.Join(", ", Ordered(removed.Select(r => r.Permission)))),
                    });
                result.Add(new RolePermissionDiffDto(role.Id, role.Name!, Ordered(added), Ordered(removed.Select(r => r.Permission))));
            }
            await db.SaveChangesAsync(ct);
            return result;
        }, cancellationToken);
        if (diffs.Count > 0) access.InvalidateAll();
        return diffs;
    }

    private static RoleDto ToDto(Guid id, string name, string? description, string? stamp, int users, IEnumerable<string> permissions) =>
        new(id, name, description, Security.Roles.AllWarehouseRoles.Contains(name), users, Ordered(permissions),
            System.Text.Encoding.UTF8.GetBytes(stamp ?? ""));

    /// <summary>Catalogue order.</summary>
    private static IReadOnlyList<string> Ordered(IEnumerable<string> permissions)
    {
        var set = permissions.ToHashSet(StringComparer.Ordinal);
        return Permissions.All.Where(set.Contains).Concat(set.Where(p => !Permissions.IsKnown(p)).OrderBy(p => p)).ToList();
    }
}

/// <summary>Permissions grouped by area with a one-line description (S-44 rows).</summary>
public static class PermissionCatalog
{
    private static readonly (string Permission, string Area, string Description)[] Entries =
    [
        (Permissions.UsersManage, "Administration", "Create users, assign roles and warehouses, activate and deactivate"),
        (Permissions.RolesManage, "Administration", "Change which permissions each role has"),
        (Permissions.SettingsManage, "Administration", "Company, regional, approval, purchasing and low-stock settings"),
        (Permissions.AuditLogView, "Administration", "See the audit log"),
        (Permissions.MasterDataView, "Master data", "See products, categories, units, warehouses, suppliers and customers"),
        (Permissions.ProductsManage, "Master data", "Create and change products, categories and units"),
        (Permissions.WarehousesManage, "Master data", "Create and change warehouses"),
        (Permissions.SuppliersManage, "Master data", "Create and change suppliers"),
        (Permissions.CustomersManage, "Master data", "Create and change customers"),
        (Permissions.ImportRun, "Master data", "Import master data from CSV"),
        (Permissions.InventoryView, "Inventory", "See stock on hand, movements, low stock and in transit"),
        (Permissions.InventoryOpeningStock, "Inventory", "Post opening stock and run the ledger reconciliation"),
        (Permissions.AdjustmentsCreate, "Inventory", "Create and submit stock adjustments"),
        (Permissions.AdjustmentsApprove, "Inventory", "Approve or reject stock adjustments"),
        (Permissions.TransfersCreate, "Inventory", "Create and submit transfers"),
        (Permissions.TransfersApprove, "Inventory", "Approve transfers and acknowledge variances"),
        (Permissions.TransfersDispatch, "Inventory", "Dispatch transfers"),
        (Permissions.TransfersReceive, "Inventory", "Receive transfers"),
        (Permissions.ReversalsPost, "Inventory", "Reverse posted receipts, dispatches and adjustments"),
        (Permissions.PurchaseOrdersView, "Purchasing", "See purchase orders and goods receipts"),
        (Permissions.PurchaseOrdersCreate, "Purchasing", "Create, submit and cancel purchase orders"),
        (Permissions.PurchaseOrdersApprove, "Purchasing", "Approve or reject purchase orders"),
        (Permissions.GoodsReceiptsPost, "Purchasing", "Post goods receipts"),
        (Permissions.SalesOrdersView, "Sales", "See sales orders and dispatches"),
        (Permissions.SalesOrdersCreate, "Sales", "Create and change sales orders"),
        (Permissions.SalesOrdersConfirm, "Sales", "Confirm sales orders (reserves stock)"),
        (Permissions.SalesDispatchesPost, "Sales", "Post sales dispatches"),
        (Permissions.DashboardView, "Insights", "See the dashboard"),
        (Permissions.ReportsView, "Insights", "Run reports"),
        (Permissions.ReportsExport, "Insights", "Export reports and lists to CSV and Excel"),
    ];

    public static readonly IReadOnlyList<PermissionAreaDto> Areas = Entries
        .GroupBy(e => e.Area)
        .Select(g => new PermissionAreaDto(g.Key, g.Select(e => new PermissionDto(e.Permission, e.Area, e.Description)).ToList()))
        .ToList();
}
