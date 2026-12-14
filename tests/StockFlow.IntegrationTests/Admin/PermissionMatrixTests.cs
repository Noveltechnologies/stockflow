using System.Net;
using StockFlow.IntegrationTests.Infrastructure;

namespace StockFlow.IntegrationTests.Admin;

/// <summary>
/// M2-11: the 6 roles × permissions of docs/requirements/specification-v1.1/04-roles-permissions.md, checked against the seeded database through
/// the authorization guard (one seeded user per role). "Scoped" counts as granted (warehouse scope is tested elsewhere).
/// Also checks the real endpoints of the administration, dashboard and report modules for every role.
/// </summary>
[Collection(WebCollection.Name)]
public class PermissionMatrixTests(StockFlowWebFactory factory)
{
    // Columns: System Admin, Inventory Mgr, Warehouse Mgr, Purchase Mgr, Sales Mgr, Viewer (Y = Yes or Scoped).
    private const string Matrix = """
        Users.Manage            Y - - - - -
        Roles.Manage            Y - - - - -
        Settings.Manage         Y - - - - -
        AuditLog.View           Y Y - - - -
        MasterData.View         Y Y Y Y Y Y
        Products.Manage         Y Y - - - -
        Warehouses.Manage       Y Y - - - -
        Suppliers.Manage        Y - - Y - -
        Customers.Manage        Y - - - Y -
        Import.Run              Y Y - - - -
        Inventory.View          Y Y Y Y Y Y
        Inventory.OpeningStock  - Y - - - -
        Adjustments.Create      - Y Y - - -
        Adjustments.Approve     - Y - - - -
        Transfers.Create        - Y Y - - -
        Transfers.Approve       - Y - - - -
        Transfers.Dispatch      - Y Y - - -
        Transfers.Receive       - Y Y - - -
        PurchaseOrders.View     Y Y Y Y - Y
        PurchaseOrders.Create   - - - Y - -
        PurchaseOrders.Approve  Y Y - - - -
        GoodsReceipts.Post      - Y Y - - -
        SalesOrders.View        Y Y Y - Y Y
        SalesOrders.Create      - - - - Y -
        SalesOrders.Confirm     - - - - Y -
        SalesDispatches.Post    - Y Y - - -
        Reversals.Post          - Y - - - -
        Dashboard.View          Y Y Y Y Y Y
        Reports.View            Y Y Y Y Y Y
        Reports.Export          Y Y Y Y Y Y
        """;

    private static readonly string[] RoleUsers = [Users.Admin, Users.Inventory, Users.Warehouse, Users.Purchasing, Users.Sales, Users.Viewer];

    public static TheoryData<string, string, bool> Cells()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var line in Matrix.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < RoleUsers.Length; i++) data.Add(RoleUsers[i], parts[0], parts[i + 1] == "Y");
        }
        return data;
    }

    [Fact]
    public void M2_11_matrix_covers_every_permission()
    {
        var inMatrix = Cells().Select(c => (string)c[1]).Distinct().Order().ToList();
        Assert.Equal(StockFlow.Application.Security.Permissions.All.Order().ToList(), inMatrix);
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public async Task M2_11_role_has_exactly_the_permissions_of_the_matrix(string user, string permission, bool granted)
    {
        var response = await factory.ClientFor(user).GetAsync($"/api/v1/test-probe/permission/{permission}");
        Assert.Equal(granted ? HttpStatusCode.OK : HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/v1/users", "Users.Manage")]
    [InlineData("/api/v1/roles", "Roles.Manage")]
    [InlineData("/api/v1/permissions", "Roles.Manage")]
    [InlineData("/api/v1/settings/options", "Settings.Manage")]
    [InlineData("/api/v1/audit-logs", "AuditLog.View")]
    [InlineData("/api/v1/dashboard", "Dashboard.View")]
    [InlineData("/api/v1/reports", "Reports.View")]
    [InlineData("/api/v1/reports/R01?format=csv", "Reports.Export")]
    public async Task M2_11_module_endpoints_follow_the_matrix(string url, string permission)
    {
        var expected = Cells().Where(c => (string)c[1] == permission).ToDictionary(c => (string)c[0], c => (bool)c[2]);
        foreach (var user in RoleUsers)
        {
            var response = await factory.ClientFor(user).GetAsync(url);
            Assert.True((expected[user] ? HttpStatusCode.OK : HttpStatusCode.Forbidden) == response.StatusCode,
                $"{user} {url}: expected {(expected[user] ? 200 : 403)}, got {(int)response.StatusCode}");
        }
    }
}
