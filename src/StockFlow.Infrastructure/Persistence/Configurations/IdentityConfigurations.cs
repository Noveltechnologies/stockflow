using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StockFlow.Application.Identity;
using StockFlow.Domain.Catalog;
using StockFlow.Domain.Identity;

namespace StockFlow.Infrastructure.Persistence.Configurations;

internal sealed class ApplicationUserConfiguration : IEntityTypeConfiguration<ApplicationUser>
{
    public void Configure(EntityTypeBuilder<ApplicationUser> b)
    {
        b.ToTable("ApplicationUser", "identity");
        b.Property(u => u.UserName).HasMaxLength(256).IsRequired();
        b.Property(u => u.Email).HasMaxLength(256).IsRequired();
        b.Property(u => u.FullName).HasMaxLength(150);
        b.Property(u => u.IsActive).HasDbDefault(true);
        b.HasIndex(u => u.Email).IsUnique().HasDatabaseName("UX_ApplicationUser_Email");
    }
}

internal sealed class ApplicationRoleConfiguration : IEntityTypeConfiguration<ApplicationRole>
{
    public void Configure(EntityTypeBuilder<ApplicationRole> b)
    {
        b.ToTable("ApplicationRole", "identity");
        b.Property(r => r.Name).HasMaxLength(256).IsRequired();
        b.Property(r => r.Description).HasMaxLength(500);
        b.HasIndex(r => r.Name).IsUnique().HasDatabaseName("UX_ApplicationRole_Name");
    }
}

internal sealed class ApplicationUserRoleConfiguration : IEntityTypeConfiguration<ApplicationUserRole>
{
    public void Configure(EntityTypeBuilder<ApplicationUserRole> b) => b.ToTable("UserRole", "identity");
}

internal sealed class UserClaimConfiguration : IEntityTypeConfiguration<IdentityUserClaim<Guid>>
{
    public void Configure(EntityTypeBuilder<IdentityUserClaim<Guid>> b) => b.ToTable("UserClaim", "identity");
}

internal sealed class UserLoginConfiguration : IEntityTypeConfiguration<IdentityUserLogin<Guid>>
{
    public void Configure(EntityTypeBuilder<IdentityUserLogin<Guid>> b) => b.ToTable("UserLogin", "identity");
}

internal sealed class RoleClaimConfiguration : IEntityTypeConfiguration<IdentityRoleClaim<Guid>>
{
    public void Configure(EntityTypeBuilder<IdentityRoleClaim<Guid>> b) => b.ToTable("RoleClaim", "identity");
}

internal sealed class UserTokenConfiguration : IEntityTypeConfiguration<IdentityUserToken<Guid>>
{
    public void Configure(EntityTypeBuilder<IdentityUserToken<Guid>> b) => b.ToTable("UserToken", "identity");
}

internal sealed class RolePermissionConfiguration : IEntityTypeConfiguration<RolePermission>
{
    public void Configure(EntityTypeBuilder<RolePermission> b)
    {
        b.ToTable("RolePermission", "identity");
        b.HasKey(x => new { x.RoleId, x.Permission });
        b.Property(x => x.Permission).Varchar(100);
        b.HasOne<ApplicationRole>().WithMany().HasForeignKey(x => x.RoleId);
    }
}

internal sealed class UserWarehouseAccessConfiguration : IEntityTypeConfiguration<UserWarehouseAccess>
{
    public void Configure(EntityTypeBuilder<UserWarehouseAccess> b)
    {
        b.ToTable("UserWarehouseAccess", "identity");
        b.HasKey(x => new { x.UserId, x.WarehouseId });
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.UserId);
        b.HasOne(x => x.Warehouse).WithMany().HasForeignKey(x => x.WarehouseId);
    }
}
