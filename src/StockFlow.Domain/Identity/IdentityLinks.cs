using StockFlow.Domain.Catalog;
using StockFlow.Domain.Common;

namespace StockFlow.Domain.Identity;

/// <summary>identity.RolePermission: a permission (name from the catalogue) granted to a role. PK (RoleId, Permission).</summary>
public class RolePermission : AuditableEntity
{
    public Guid RoleId { get; set; }
    public string Permission { get; set; } = "";
}

/// <summary>identity.UserWarehouseAccess: warehouses a scoped user may act on (D10). PK (UserId, WarehouseId).</summary>
public class UserWarehouseAccess : AuditableEntity
{
    public Guid UserId { get; set; }
    public int WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
}
