using MudBlazor;
using StockFlow.Application.Security;

namespace StockFlow.Web.Services;

public enum NavBadge { None, PurchaseOrders, Adjustments, Transfers }

public sealed record NavItem(string Title, string Href, string Permission, string Icon, NavBadge Badge = NavBadge.None);

public sealed record NavGroup(string? Title, IReadOnlyList<NavItem> Items);

/// <summary>Left navigation (S-06): groups, items, routes and permissions from the UI spec screen catalogue.</summary>
public static class NavCatalog
{
    public static readonly IReadOnlyList<NavGroup> Groups =
    [
        new(null,
        [
            new("Dashboard", "/", Permissions.DashboardView, Icons.Material.Outlined.Dashboard),
            new("Warehouses", "/warehouses", Permissions.MasterDataView, Icons.Material.Outlined.Warehouse),
        ]),
        new("Catalog",
        [
            new("Products", "/products", Permissions.MasterDataView, Icons.Material.Outlined.Inventory2),
            new("Categories", "/categories", Permissions.MasterDataView, Icons.Material.Outlined.Category),
            new("Units", "/units", Permissions.MasterDataView, Icons.Material.Outlined.Straighten),
        ]),
        new("Partners",
        [
            new("Suppliers", "/suppliers", Permissions.MasterDataView, Icons.Material.Outlined.LocalShipping),
            new("Customers", "/customers", Permissions.MasterDataView, Icons.Material.Outlined.People),
        ]),
        new("Inventory",
        [
            new("Stock on hand", "/inventory", Permissions.InventoryView, Icons.Material.Outlined.Layers),
            new("Movements", "/inventory/movements", Permissions.InventoryView, Icons.Material.Outlined.SwapVert),
            new("Low stock", "/inventory/low-stock", Permissions.InventoryView, Icons.Material.Outlined.TrendingDown),
            new("In transit", "/inventory/in-transit", Permissions.InventoryView, Icons.Material.Outlined.LocalShipping),
            new("Adjustments", "/adjustments", Permissions.InventoryView, Icons.Material.Outlined.Tune, NavBadge.Adjustments),
            new("Transfers", "/transfers", Permissions.InventoryView, Icons.Material.Outlined.CompareArrows, NavBadge.Transfers),
        ]),
        new("Purchasing",
        [
            new("Purchase orders", "/purchase-orders", Permissions.PurchaseOrdersView, Icons.Material.Outlined.ShoppingCart, NavBadge.PurchaseOrders),
            new("Goods receipts", "/goods-receipts", Permissions.PurchaseOrdersView, Icons.Material.Outlined.MoveToInbox),
        ]),
        new("Sales",
        [
            new("Sales orders", "/sales-orders", Permissions.SalesOrdersView, Icons.Material.Outlined.ReceiptLong),
            new("Dispatches", "/dispatches", Permissions.SalesOrdersView, Icons.Material.Outlined.Outbox),
        ]),
        new("Insights",
        [
            new("Reports", "/reports", Permissions.ReportsView, Icons.Material.Outlined.Assessment),
            new("Imports", "/imports", Permissions.ImportRun, Icons.Material.Outlined.UploadFile),
        ]),
        new("Administration",
        [
            new("Users", "/admin/users", Permissions.UsersManage, Icons.Material.Outlined.ManageAccounts),
            new("Roles", "/admin/roles", Permissions.RolesManage, Icons.Material.Outlined.AdminPanelSettings),
            new("Settings", "/admin/settings", Permissions.SettingsManage, Icons.Material.Outlined.Settings),
            new("Audit log", "/admin/audit", Permissions.AuditLogView, Icons.Material.Outlined.History),
        ]),
    ];

    /// <summary>Groups with only the items the user may open; empty groups removed.</summary>
    public static IReadOnlyList<NavGroup> For(Func<string, bool> hasPermission) =>
        Groups.Select(g => g with { Items = g.Items.Where(i => hasPermission(i.Permission)).ToList() })
              .Where(g => g.Items.Count > 0).ToList();
}
