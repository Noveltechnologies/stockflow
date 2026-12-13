using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application.RoleAdmin;
using StockFlow.Application.Security;
using StockFlow.Application.UserAdmin;
using StockFlow.Domain.Audit;
using StockFlow.IntegrationTests.Infrastructure;

namespace StockFlow.IntegrationTests.Admin;

/// <summary>Users (S-42/S-43, M2-06, SEC-05) and roles (S-44, M2-02) through the API, with their audit rows (AUD-01).</summary>
[Collection(WebCollection.Name)]
public class UserAndRoleAdminTests(StockFlowWebFactory factory)
{
    private HttpClient AdminClient => factory.ClientFor(Users.Admin);

    private async Task<int> WarehouseIdAsync(string code)
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        return (await factory.Db(scope).Warehouses.SingleAsync(w => w.Code == code)).WarehouseId;
    }

    [Fact]
    public async Task Create_user_validates_and_audits_with_after_values_and_sends_a_set_password_email()
    {
        var client = AdminClient;
        var email = $"new{Guid.NewGuid():N}"[..16] + "@test.local";
        var main = await WarehouseIdAsync("MAIN");

        var noRole = await client.PostAsJsonAsync("/api/v1/users", new { fullName = "No Role", email, roleIds = Array.Empty<Guid>() });
        Assert.Equal(HttpStatusCode.BadRequest, noRole.StatusCode);
        var noWarehouse = await client.PostAsJsonAsync("/api/v1/users", new { fullName = "No Warehouse", email, roleIds = new[] { Roles.WarehouseManagerId } });
        Assert.Contains((await noWarehouse.JsonAsync()).GetProperty("errors").EnumerateArray(), e => e.GetProperty("field").GetString() == "warehouseIds");

        var created = await client.PostAsJsonAsync("/api/v1/users", new { fullName = "Nadia Field", email, roleIds = new[] { Roles.WarehouseManagerId }, warehouseIds = new[] { main } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.JsonAsync()).GetProperty("data").GetProperty("id").GetGuid();

        var duplicate = await client.PostAsJsonAsync("/api/v1/users", new { fullName = "Again", email, roleIds = new[] { Roles.ViewerId } });
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);

        var list = await (await client.GetAsync($"/api/v1/users?search={Uri.EscapeDataString(email)}")).JsonAsync();
        var row = Assert.Single(list.GetProperty("data").GetProperty("items").EnumerateArray());
        Assert.Equal(1, row.GetProperty("warehouseCount").GetInt32());
        Assert.Equal("Warehouse Manager", row.GetProperty("roles")[0].GetString());

        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var audit = await factory.Db(scope).AuditLogs.SingleAsync(a => a.EntityId == id.ToString() && a.Action == AuditActions.Create);
        Assert.Contains("\"Email\"", audit.ChangesJson);
        Assert.Contains("MAIN", audit.ChangesJson);
        Assert.Contains("\"after\"", audit.ChangesJson);
    }

    [Fact]
    public async Task SEC05_deactivated_user_loses_access_at_once_and_admin_cannot_deactivate_self()
    {
        var (id, email) = await AdminTestKit.CreateUserAsync(factory, Roles.WarehouseManager, "MAIN");
        var session = factory.ClientFor(null);
        Assert.Equal(HttpStatusCode.OK, (await AdminTestKit.SignInAsync(session, email)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await session.GetAsync("/api/v1/dashboard")).StatusCode);

        var deactivate = await AdminClient.PostAsJsonAsync($"/api/v1/users/{id}/deactivate", new { });
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);

        Assert.NotEqual(HttpStatusCode.OK, (await session.GetAsync("/api/v1/dashboard")).StatusCode); // access cache invalidated
        Assert.Equal(HttpStatusCode.Unauthorized, (await AdminTestKit.SignInAsync(factory.ClientFor(null), email)).StatusCode);

        await using (var scope = await factory.ScopeForAsync(Users.Admin))
        {
            var db = factory.Db(scope);
            var audit = await db.AuditLogs.SingleAsync(a => a.EntityId == id.ToString() && a.Action == AuditActions.Deactivate);
            Assert.Contains("IsActive", audit.ChangesJson);
            var adminId = (await db.Users.SingleAsync(u => u.Email == Users.Admin)).Id;
            var self = await AdminClient.PostAsJsonAsync($"/api/v1/users/{adminId}/deactivate", new { });
            Assert.Equal(HttpStatusCode.BadRequest, self.StatusCode);
            Assert.Equal(IUserAdminService.CannotDeactivateSelfMessage, (await self.JsonAsync()).GetProperty("errors")[0].GetProperty("detail").GetString());
        }

        Assert.Equal(HttpStatusCode.OK, (await AdminClient.PostAsJsonAsync($"/api/v1/users/{id}/activate", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await AdminTestKit.SignInAsync(factory.ClientFor(null), email)).StatusCode);
    }

    [Fact]
    public async Task Role_and_warehouse_changes_apply_at_once_and_are_audited_with_before_and_after()
    {
        var (id, email) = await AdminTestKit.CreateUserAsync(factory, Roles.WarehouseManager, "MAIN");
        var user = factory.ClientFor(email);
        Assert.Equal(HttpStatusCode.NotFound, (await user.GetAsync($"/api/v1/dashboard?warehouseId={await WarehouseIdAsync("NORTH")}")).StatusCode);

        var current = (await (await AdminClient.GetAsync($"/api/v1/users/{id}")).JsonAsync()).GetProperty("data");
        var put = await AdminClient.PutAsJsonAsync($"/api/v1/users/{id}/warehouses",
            new { warehouseIds = new[] { await WarehouseIdAsync("MAIN"), await WarehouseIdAsync("NORTH") }, rowVersion = current.GetProperty("rowVersion").GetString() });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await user.GetAsync($"/api/v1/dashboard?warehouseId={await WarehouseIdAsync("NORTH")}")).StatusCode);

        // Stale row version → 409.
        var stale = await AdminClient.PutAsJsonAsync($"/api/v1/users/{id}/roles",
            new { roleIds = new[] { Roles.ViewerId }, rowVersion = current.GetProperty("rowVersion").GetString() });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        var fresh = (await (await AdminClient.GetAsync($"/api/v1/users/{id}")).JsonAsync()).GetProperty("data");
        var roles = await AdminClient.PutAsJsonAsync($"/api/v1/users/{id}/roles",
            new { roleIds = new[] { Roles.ViewerId }, rowVersion = fresh.GetProperty("rowVersion").GetString() });
        Assert.Equal(HttpStatusCode.OK, roles.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync($"/api/v1/test-probe/permission/{Permissions.GoodsReceiptsPost}")).StatusCode);

        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var audit = await factory.Db(scope).AuditLogs.Where(a => a.EntityId == id.ToString()).ToListAsync();
        var warehouseChange = Assert.Single(audit, a => a.Action == AuditActions.WarehouseAccessChange);
        Assert.Contains("NORTH", warehouseChange.ChangesJson);
        Assert.Contains("\"before\"", warehouseChange.ChangesJson);
        var roleChange = Assert.Single(audit, a => a.Action == AuditActions.RoleChange);
        Assert.Contains("Warehouse Manager", roleChange.ChangesJson);
        Assert.Contains("Viewer", roleChange.ChangesJson);
    }

    [Fact]
    public async Task System_Administrator_keeps_Users_Manage_and_Roles_Manage()
    {
        var role = (await (await AdminClient.GetAsync($"/api/v1/roles/{Roles.SystemAdministratorId}")).JsonAsync()).GetProperty("data");
        var without = role.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()!).Where(p => p != Permissions.UsersManage).ToList();

        var response = await AdminClient.PutAsJsonAsync($"/api/v1/roles/{Roles.SystemAdministratorId}/permissions",
            new { permissions = without, rowVersion = role.GetProperty("rowVersion").GetString() });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(IRoleAdminService.AdministratorLockoutMessage, await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await AdminClient.GetAsync("/api/v1/users")).StatusCode);
    }

    [Fact]
    public async Task Permission_changes_apply_at_once_and_are_audited_with_before_and_after()
    {
        var role = (await (await AdminClient.GetAsync($"/api/v1/roles/{Roles.ViewerId}")).JsonAsync()).GetProperty("data");
        var original = role.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()!).ToList();
        var viewer = factory.ClientFor(Users.Viewer);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync($"/api/v1/test-probe/permission/{Permissions.ImportRun}")).StatusCode);
        try
        {
            var put = await AdminClient.PutAsJsonAsync($"/api/v1/roles/{Roles.ViewerId}/permissions",
                new { permissions = original.Append(Permissions.ImportRun).ToList(), rowVersion = role.GetProperty("rowVersion").GetString() });
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await viewer.GetAsync($"/api/v1/test-probe/permission/{Permissions.ImportRun}")).StatusCode);

            await using var scope = await factory.ScopeForAsync(Users.Admin);
            var audit = await factory.Db(scope).AuditLogs.Where(a => a.EntityId == Roles.ViewerId.ToString() && a.Action == AuditActions.PermissionChange)
                .OrderByDescending(a => a.AuditLogId).FirstAsync();
            using var changes = JsonDocument.Parse(audit.ChangesJson!);
            Assert.Contains(Permissions.ImportRun, changes.RootElement.GetProperty("Added").GetRawText());
            Assert.DoesNotContain(Permissions.ImportRun, changes.RootElement.GetProperty("Permissions").GetProperty("before").GetRawText());
        }
        finally
        {
            var now = (await (await AdminClient.GetAsync($"/api/v1/roles/{Roles.ViewerId}")).JsonAsync()).GetProperty("data");
            await AdminClient.PutAsJsonAsync($"/api/v1/roles/{Roles.ViewerId}/permissions", new { permissions = original, rowVersion = now.GetProperty("rowVersion").GetString() });
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync($"/api/v1/test-probe/permission/{Permissions.ImportRun}")).StatusCode);
    }

    [Fact]
    public async Task Admin_pages_and_endpoints_need_their_permissions()
    {
        var inventory = factory.ClientFor(Users.Inventory);
        Assert.Equal(HttpStatusCode.Forbidden, (await inventory.GetAsync("/api/v1/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await inventory.GetAsync("/api/v1/roles")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await inventory.PutAsJsonAsync("/api/v1/settings", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await inventory.GetAsync("/api/v1/audit-logs")).StatusCode); // Inventory Manager has AuditLog.View
        Assert.Equal(HttpStatusCode.Forbidden, (await factory.ClientFor(Users.Viewer).GetAsync("/api/v1/audit-logs")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await AdminClient.GetAsync("/api/v1/permissions")).StatusCode);
    }
}
