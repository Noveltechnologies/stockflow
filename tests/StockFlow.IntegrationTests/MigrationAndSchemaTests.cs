using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Security;
using StockFlow.Domain.Catalog;
using StockFlow.Domain.Inventory;
using StockFlow.IntegrationTests.Infrastructure;

namespace StockFlow.IntegrationTests;

[Collection(WebCollection.Name)]
public class MigrationAndSchemaTests(StockFlowWebFactory factory)
{
    [Fact]
    public async Task All_migrations_are_applied_and_model_matches()
    {
        await using var scope = await factory.ScopeForAsync(null);
        var db = factory.Db(scope);

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(db.Database.GetMigrations(), await db.Database.GetAppliedMigrationsAsync());
        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public async Task Seed_migration_creates_roles_permission_matrix_and_company_settings()
    {
        await using var scope = await factory.ScopeForAsync(null);
        var db = factory.Db(scope);

        var roles = await db.Roles.Select(r => r.Name).ToListAsync();
        Assert.Equal(Roles.Definitions.Select(d => d.Name).Order(), roles.Order());
        Assert.Equal(Roles.Definitions.Sum(d => d.Permissions.Count), await db.RolePermissions.CountAsync());

        var settings = await db.CompanySettings.SingleAsync();
        Assert.Equal("USD", settings.CurrencyCode);
        Assert.Equal(5000m, settings.PoApprovalThreshold);
    }

    [Fact]
    public async Task Database_protections_are_in_place()
    {
        await using var connection = new SqlConnection(factory.ConnectionString);
        await connection.OpenAsync();

        Assert.Equal(true, await Scalar(connection, "SELECT is_read_committed_snapshot_on FROM sys.databases WHERE database_id = DB_ID()"));
        Assert.Equal(3, await Scalar(connection, """
            SELECT COUNT(DISTINCT p.major_id) FROM sys.database_permissions p
            JOIN sys.database_principals r ON r.principal_id = p.grantee_principal_id
            WHERE r.name = 'stockflow_app' AND p.state = 'D' AND p.permission_name IN ('UPDATE','DELETE')
            """));
    }

    [Fact]
    public async Task Check_constraint_rejects_negative_quantity_on_hand()
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var db = factory.Db(scope);
        var product = await CreateProductAsync(db, "NEG");
        var main = await db.Warehouses.SingleAsync(w => w.Code == "MAIN");

        db.InventoryBalances.Add(new InventoryBalance { ProductId = product.ProductId, WarehouseId = main.WarehouseId, QuantityOnHand = -1, LastUpdatedAt = DateTime.UtcNow });

        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Contains("CK_InventoryBalance_QuantityOnHand", ex.InnerException?.Message);
    }

    [Fact]
    public async Task Standard_columns_are_stamped_by_the_interceptor()
    {
        await using var scope = await factory.ScopeForAsync(Users.Admin);
        var db = factory.Db(scope);
        var product = await CreateProductAsync(db, "STAMP");
        var admin = await db.Users.SingleAsync(u => u.Email == Users.Admin);

        Assert.Equal(admin.Id, product.CreatedBy);
        Assert.NotEqual(default, product.CreatedAt);
        Assert.Equal(DateTimeKind.Utc, product.CreatedAt.Kind);
        Assert.NotEmpty(product.RowVersion);
    }

    internal static async Task<Product> CreateProductAsync(StockFlow.Infrastructure.Persistence.StockFlowDbContext db, string prefix)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var uom = new UnitOfMeasure { Code = $"U{suffix}", Name = $"Unit {suffix}" };
        var category = new Category { Name = $"Cat {suffix}" };
        db.AddRange(uom, category);
        await db.SaveChangesAsync();
        var product = new Product { Sku = $"{prefix}-{suffix}", Name = $"Product {suffix}", CategoryId = category.CategoryId, UnitOfMeasureId = uom.UnitOfMeasureId };
        db.Products.Add(product);
        await db.SaveChangesAsync();
        return product;
    }

    private static async Task<object?> Scalar(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync();
    }
}
