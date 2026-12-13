using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StockFlow.Application.Identity;
using StockFlow.Application.Security;
using StockFlow.Domain.Catalog;
using StockFlow.Domain.Identity;

namespace StockFlow.Infrastructure.Persistence;

/// <summary>
/// Development/test-only seed: three warehouses and one demo user per role (password <see cref="DemoPassword"/>).
/// Idempotent. Roles, role permissions and CompanySetting come from the seed migration, not from here.
/// Demo master data and documents are seeded by a later module.
/// </summary>
public sealed class DemoDataSeeder(StockFlowDbContext db, UserManager<ApplicationUser> users, ILogger<DemoDataSeeder> logger)
{
    public const string DemoPassword = "StockFlow!2026";

    public sealed record DemoUser(string Email, string FullName, string Role, string[] WarehouseCodes);

    public static readonly IReadOnlyList<DemoUser> Users =
    [
        new("admin@stockflow.local", "Alex Morgan", Roles.SystemAdministrator, []),
        new("inventory@stockflow.local", "Priya Nair", Roles.InventoryManager, []),
        new("warehouse@stockflow.local", "Tom Okafor", Roles.WarehouseManager, ["MAIN"]),
        new("warehouse2@stockflow.local", "Lena Brandt", Roles.WarehouseManager, ["NORTH"]),
        new("purchasing@stockflow.local", "Marcus Lee", Roles.PurchaseManager, ["MAIN", "NORTH"]),
        new("sales@stockflow.local", "Aisha Rahman", Roles.SalesManager, ["MAIN", "SOUTH"]),
        new("viewer@stockflow.local", "Victor Hale", Roles.Viewer, []),
    ];

    public static readonly IReadOnlyList<Warehouse> Warehouses =
    [
        new() { Code = "MAIN", Name = "Main Warehouse", AddressLine1 = "1 Harbour Road", City = "Springfield", Country = "United States" },
        new() { Code = "NORTH", Name = "North Depot", AddressLine1 = "200 North Avenue", City = "Riverton", Country = "United States" },
        new() { Code = "SOUTH", Name = "South Depot", AddressLine1 = "45 South Street", City = "Lakeside", Country = "United States" },
    ];

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        foreach (var w in Warehouses)
        {
            if (!await db.Warehouses.AnyAsync(x => x.Code == w.Code, cancellationToken))
                db.Warehouses.Add(new Warehouse { Code = w.Code, Name = w.Name, AddressLine1 = w.AddressLine1, City = w.City, Country = w.Country });
        }
        await db.SaveChangesAsync(cancellationToken);
        var warehouseIds = await db.Warehouses.ToDictionaryAsync(w => w.Code, w => w.WarehouseId, cancellationToken);

        foreach (var demo in Users)
        {
            var user = await users.FindByEmailAsync(demo.Email);
            if (user is null)
            {
                user = new ApplicationUser { UserName = demo.Email, Email = demo.Email, EmailConfirmed = true, FullName = demo.FullName, IsActive = true };
                var created = await users.CreateAsync(user, DemoPassword);
                if (!created.Succeeded)
                    throw new InvalidOperationException($"Could not create demo user {demo.Email}: {string.Join("; ", created.Errors.Select(e => e.Description))}");
                logger.LogInformation("Created demo user {Email} ({Role})", demo.Email, demo.Role);
            }
            if (!await users.IsInRoleAsync(user, demo.Role))
                await users.AddToRoleAsync(user, demo.Role);
            foreach (var code in demo.WarehouseCodes)
            {
                var wid = warehouseIds[code];
                if (!await db.UserWarehouseAccesses.AnyAsync(a => a.UserId == user.Id && a.WarehouseId == wid, cancellationToken))
                    db.UserWarehouseAccesses.Add(new UserWarehouseAccess { UserId = user.Id, WarehouseId = wid });
            }
        }
        await db.SaveChangesAsync(cancellationToken);
    }
}
