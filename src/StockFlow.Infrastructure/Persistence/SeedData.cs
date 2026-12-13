using Microsoft.EntityFrameworkCore;
using StockFlow.Application.Identity;
using StockFlow.Application.Security;
using StockFlow.Domain.Common;
using StockFlow.Domain.Identity;
using StockFlow.Domain.Setup;

namespace StockFlow.Infrastructure.Persistence;

/// <summary>
/// Reference data created by the seed migration: the six roles with exactly the permission matrix of
/// 04-roles-permissions.md, and the singleton CompanySetting row with defaults. Values are fixed so the model
/// is deterministic; changing the matrix in <see cref="Roles.Definitions"/> requires a new migration.
/// </summary>
internal static class SeedData
{
    private static readonly DateTime SeedTime = new(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc);

    public static void Apply(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ApplicationRole>().HasData(Roles.Definitions.Select(r => new ApplicationRole
        {
            Id = r.Id,
            Name = r.Name,
            NormalizedName = r.Name.ToUpperInvariant(),
            ConcurrencyStamp = r.Id.ToString(),
            Description = r.Description,
            CreatedAt = SeedTime,
            CreatedBy = SystemUser.Id,
        }));

        modelBuilder.Entity<RolePermission>().HasData(Roles.Definitions.SelectMany(r => r.Permissions.Select(p => new RolePermission
        {
            RoleId = r.Id,
            Permission = p,
            CreatedAt = SeedTime,
            CreatedBy = SystemUser.Id,
        })));

        modelBuilder.Entity<CompanySetting>().HasData(new
        {
            Id = CompanySetting.SingletonId,
            CompanyName = "StockFlow",
            CurrencyCode = "USD",
            BusinessTimeZone = "UTC",
            PoApprovalThreshold = 5000m,
            AdjustmentApprovalThreshold = 1000m,
            ReceiptTolerancePercent = 0m,
            DefaultTaxRatePercent = 0m,
            LowStockDigestEnabled = false,
            LowStockDigestTime = new TimeOnly(7, 0),
            CreatedAt = SeedTime,
            CreatedBy = SystemUser.Id,
        });
    }
}
