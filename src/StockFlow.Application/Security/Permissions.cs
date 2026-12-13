using System.Reflection;

namespace StockFlow.Application.Security;

/// <summary>
/// The permission catalogue (04-roles-permissions.md). Access is checked by permission, never by role name.
/// Use these constants in <c>[HasPermission(...)]</c>, <c>[Authorize(Policy = ...)]</c> and IAuthorizationGuard.Require.
/// </summary>
public static class Permissions
{
    public const string UsersManage = "Users.Manage";
    public const string RolesManage = "Roles.Manage";
    public const string SettingsManage = "Settings.Manage";
    public const string AuditLogView = "AuditLog.View";
    public const string MasterDataView = "MasterData.View";
    /// <summary>Includes categories and units.</summary>
    public const string ProductsManage = "Products.Manage";
    public const string WarehousesManage = "Warehouses.Manage";
    public const string SuppliersManage = "Suppliers.Manage";
    public const string CustomersManage = "Customers.Manage";
    public const string ImportRun = "Import.Run";
    public const string InventoryView = "Inventory.View";
    public const string InventoryOpeningStock = "Inventory.OpeningStock";
    public const string AdjustmentsCreate = "Adjustments.Create";
    public const string AdjustmentsApprove = "Adjustments.Approve";
    public const string TransfersCreate = "Transfers.Create";
    public const string TransfersApprove = "Transfers.Approve";
    public const string TransfersDispatch = "Transfers.Dispatch";
    public const string TransfersReceive = "Transfers.Receive";
    public const string PurchaseOrdersView = "PurchaseOrders.View";
    public const string PurchaseOrdersCreate = "PurchaseOrders.Create";
    public const string PurchaseOrdersApprove = "PurchaseOrders.Approve";
    public const string GoodsReceiptsPost = "GoodsReceipts.Post";
    public const string SalesOrdersView = "SalesOrders.View";
    public const string SalesOrdersCreate = "SalesOrders.Create";
    public const string SalesOrdersConfirm = "SalesOrders.Confirm";
    public const string SalesDispatchesPost = "SalesDispatches.Post";
    public const string ReversalsPost = "Reversals.Post";
    public const string DashboardView = "Dashboard.View";
    public const string ReportsView = "Reports.View";
    public const string ReportsExport = "Reports.Export";

    /// <summary>Every permission name, in catalogue order.</summary>
    public static readonly IReadOnlyList<string> All = typeof(Permissions)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(f => f.IsLiteral && f.FieldType == typeof(string))
        .Select(f => (string)f.GetRawConstantValue()!)
        .ToList();

    private static readonly HashSet<string> AllSet = new(All, StringComparer.Ordinal);

    public static bool IsKnown(string permission) => AllSet.Contains(permission);
}

/// <summary>The six seeded roles with fixed ids (seed migration) and their default permissions (the matrix).</summary>
public static class Roles
{
    public const string SystemAdministrator = "System Administrator";
    public const string InventoryManager = "Inventory Manager";
    public const string WarehouseManager = "Warehouse Manager";
    public const string PurchaseManager = "Purchase Manager";
    public const string SalesManager = "Sales Manager";
    public const string Viewer = "Viewer";

    public static readonly Guid SystemAdministratorId = new("a1000000-0000-0000-0000-000000000001");
    public static readonly Guid InventoryManagerId = new("a1000000-0000-0000-0000-000000000002");
    public static readonly Guid WarehouseManagerId = new("a1000000-0000-0000-0000-000000000003");
    public static readonly Guid PurchaseManagerId = new("a1000000-0000-0000-0000-000000000004");
    public static readonly Guid SalesManagerId = new("a1000000-0000-0000-0000-000000000005");
    public static readonly Guid ViewerId = new("a1000000-0000-0000-0000-000000000006");

    /// <summary>Roles that act on all warehouses (04-roles-permissions "Warehouse scope"); the others use UserWarehouseAccess.</summary>
    public static readonly IReadOnlySet<string> AllWarehouseRoles =
        new HashSet<string>([SystemAdministrator, InventoryManager, Viewer], StringComparer.OrdinalIgnoreCase);

    public sealed record RoleDefinition(Guid Id, string Name, string Description, IReadOnlyList<string> Permissions);

    public static readonly IReadOnlyList<RoleDefinition> Definitions =
    [
        new(SystemAdministratorId, SystemAdministrator, "Runs the system: users, roles, settings, master data. Does not process stock documents.",
        [
            Permissions.UsersManage, Permissions.RolesManage, Permissions.SettingsManage, Permissions.AuditLogView,
            Permissions.MasterDataView, Permissions.ProductsManage, Permissions.WarehousesManage, Permissions.SuppliersManage,
            Permissions.CustomersManage, Permissions.ImportRun, Permissions.InventoryView, Permissions.PurchaseOrdersView,
            Permissions.PurchaseOrdersApprove, Permissions.SalesOrdersView, Permissions.DashboardView, Permissions.ReportsView,
            Permissions.ReportsExport,
        ]),
        new(InventoryManagerId, InventoryManager, "Owns stock accuracy across all warehouses: approvals, adjustments, transfers, reversals.",
        [
            Permissions.AuditLogView, Permissions.MasterDataView, Permissions.ProductsManage, Permissions.WarehousesManage,
            Permissions.ImportRun, Permissions.InventoryView, Permissions.InventoryOpeningStock, Permissions.AdjustmentsCreate,
            Permissions.AdjustmentsApprove, Permissions.TransfersCreate, Permissions.TransfersApprove, Permissions.TransfersDispatch,
            Permissions.TransfersReceive, Permissions.PurchaseOrdersView, Permissions.PurchaseOrdersApprove, Permissions.GoodsReceiptsPost,
            Permissions.SalesOrdersView, Permissions.SalesDispatchesPost, Permissions.ReversalsPost, Permissions.DashboardView,
            Permissions.ReportsView, Permissions.ReportsExport,
        ]),
        new(WarehouseManagerId, WarehouseManager, "Runs assigned warehouses: receipts, dispatches, transfers, adjustments.",
        [
            Permissions.MasterDataView, Permissions.InventoryView, Permissions.AdjustmentsCreate, Permissions.TransfersCreate,
            Permissions.TransfersDispatch, Permissions.TransfersReceive, Permissions.PurchaseOrdersView, Permissions.GoodsReceiptsPost,
            Permissions.SalesOrdersView, Permissions.SalesDispatchesPost, Permissions.DashboardView, Permissions.ReportsView,
            Permissions.ReportsExport,
        ]),
        new(PurchaseManagerId, PurchaseManager, "Buys stock for assigned warehouses: suppliers and purchase orders.",
        [
            Permissions.MasterDataView, Permissions.SuppliersManage, Permissions.InventoryView, Permissions.PurchaseOrdersView,
            Permissions.PurchaseOrdersCreate, Permissions.DashboardView, Permissions.ReportsView, Permissions.ReportsExport,
        ]),
        new(SalesManagerId, SalesManager, "Sells from assigned warehouses: customers and sales orders.",
        [
            Permissions.MasterDataView, Permissions.CustomersManage, Permissions.InventoryView, Permissions.SalesOrdersView,
            Permissions.SalesOrdersCreate, Permissions.SalesOrdersConfirm, Permissions.DashboardView, Permissions.ReportsView,
            Permissions.ReportsExport,
        ]),
        new(ViewerId, Viewer, "Read-only access to stock, orders, dashboard and reports in all warehouses.",
        [
            Permissions.MasterDataView, Permissions.InventoryView, Permissions.PurchaseOrdersView, Permissions.SalesOrdersView,
            Permissions.DashboardView, Permissions.ReportsView, Permissions.ReportsExport,
        ]),
    ];
}
