using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StockFlow.Domain.Catalog;

namespace StockFlow.Infrastructure.Persistence.Configurations;

internal sealed class CategoryConfiguration : IEntityTypeConfiguration<Category>
{
    public void Configure(EntityTypeBuilder<Category> b)
    {
        b.ToTable("Category", "catalog", t => t.HasCheckConstraint("CK_Category_NotOwnParent", "[ParentCategoryId] IS NULL OR [ParentCategoryId] <> [CategoryId]"));
        b.HasKey(x => x.CategoryId);
        b.Property(x => x.Name).HasMaxLength(100);
        b.Property(x => x.IsActive).HasDbDefault(true);
        b.HasOne(x => x.ParentCategory).WithMany(x => x.SubCategories).HasForeignKey(x => x.ParentCategoryId);
        // Unique within parent; HasFilter(null) so root names (NULL parent) are unique too.
        b.HasIndex(x => new { x.ParentCategoryId, x.Name }).IsUnique().HasFilter(null);
        b.HasRowVersion();
    }
}

internal sealed class UnitOfMeasureConfiguration : IEntityTypeConfiguration<UnitOfMeasure>
{
    public void Configure(EntityTypeBuilder<UnitOfMeasure> b)
    {
        b.ToTable("UnitOfMeasure", "catalog");
        b.HasKey(x => x.UnitOfMeasureId);
        b.Property(x => x.Code).HasMaxLength(10);
        b.Property(x => x.Name).HasMaxLength(50);
        b.Property(x => x.AllowsDecimal).HasDbDefault(false);
        b.Property(x => x.IsActive).HasDbDefault(true);
        b.HasIndex(x => x.Code).IsUnique();
        b.HasRowVersion();
    }
}

internal sealed class ProductConfiguration : IEntityTypeConfiguration<Product>
{
    public void Configure(EntityTypeBuilder<Product> b)
    {
        b.ToTable("Product", "catalog", t =>
        {
            t.HasCheckConstraint("CK_Product_MinimumStock", "[MinimumStock] >= 0");
            t.HasCheckConstraint("CK_Product_AverageCost", "[AverageCost] >= 0");
            t.HasCheckConstraint("CK_Product_Prices", "([DefaultPurchasePrice] IS NULL OR [DefaultPurchasePrice] >= 0) AND ([DefaultSalesPrice] IS NULL OR [DefaultSalesPrice] >= 0)");
        });
        b.HasKey(x => x.ProductId);
        b.Property(x => x.Sku).HasMaxLength(50);
        b.Property(x => x.Name).HasMaxLength(200);
        b.Property(x => x.Description).HasMaxLength(2000);
        b.Property(x => x.Barcode).HasMaxLength(50);
        b.Property(x => x.MinimumStock).HasDbDefault(0m);
        b.Property(x => x.AverageCost).HasDbDefault(0m);
        b.Property(x => x.HasTransactions).HasDbDefault(false);
        b.Property(x => x.IsActive).HasDbDefault(true);
        b.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId);
        b.HasOne(x => x.UnitOfMeasure).WithMany().HasForeignKey(x => x.UnitOfMeasureId);
        b.HasIndex(x => x.Sku).IsUnique();
        b.HasIndex(x => x.Barcode).IsUnique().HasFilter("[Barcode] IS NOT NULL");
        b.HasIndex(x => x.Name);
        b.HasIndex(x => x.CategoryId);
        b.HasIndex(x => x.IsActive);
        b.HasRowVersion();
    }
}

internal sealed class WarehouseConfiguration : IEntityTypeConfiguration<Warehouse>
{
    public void Configure(EntityTypeBuilder<Warehouse> b)
    {
        b.ToTable("Warehouse", "catalog");
        b.HasKey(x => x.WarehouseId);
        b.Property(x => x.Code).HasMaxLength(20);
        b.Property(x => x.Name).HasMaxLength(100);
        b.Property(x => x.AddressLine1).HasMaxLength(200);
        b.Property(x => x.AddressLine2).HasMaxLength(200);
        b.Property(x => x.City).HasMaxLength(100);
        b.Property(x => x.Region).HasMaxLength(100);
        b.Property(x => x.PostalCode).HasMaxLength(20);
        b.Property(x => x.Country).HasMaxLength(100);
        b.Property(x => x.ContactPerson).HasMaxLength(100);
        b.Property(x => x.Phone).HasMaxLength(30);
        b.Property(x => x.Email).HasMaxLength(256);
        b.Property(x => x.IsActive).HasDbDefault(true);
        b.HasIndex(x => x.Code).IsUnique();
        b.HasRowVersion();
    }
}

internal sealed class SupplierConfiguration : IEntityTypeConfiguration<Supplier>
{
    public void Configure(EntityTypeBuilder<Supplier> b)
    {
        b.ToTable("Supplier", "catalog");
        b.HasKey(x => x.SupplierId);
        b.Property(x => x.Code).HasMaxLength(20);
        b.Property(x => x.Name).HasMaxLength(200);
        b.Property(x => x.ContactPerson).HasMaxLength(100);
        b.Property(x => x.Phone).HasMaxLength(30);
        b.Property(x => x.Email).HasMaxLength(256);
        b.Property(x => x.AddressLine1).HasMaxLength(200);
        b.Property(x => x.AddressLine2).HasMaxLength(200);
        b.Property(x => x.City).HasMaxLength(100);
        b.Property(x => x.Region).HasMaxLength(100);
        b.Property(x => x.PostalCode).HasMaxLength(20);
        b.Property(x => x.Country).HasMaxLength(100);
        b.Property(x => x.TaxIdentifier).HasMaxLength(50);
        b.Property(x => x.IsActive).HasDbDefault(true);
        b.HasIndex(x => x.Code).IsUnique();
        b.HasRowVersion();
    }
}

internal sealed class CustomerConfiguration : IEntityTypeConfiguration<Customer>
{
    public void Configure(EntityTypeBuilder<Customer> b)
    {
        b.ToTable("Customer", "catalog");
        b.HasKey(x => x.CustomerId);
        b.Property(x => x.Code).HasMaxLength(20);
        b.Property(x => x.Name).HasMaxLength(200);
        b.Property(x => x.ContactPerson).HasMaxLength(100);
        b.Property(x => x.Phone).HasMaxLength(30);
        b.Property(x => x.Email).HasMaxLength(256);
        b.Property(x => x.BillingAddressLine1).HasMaxLength(200);
        b.Property(x => x.BillingAddressLine2).HasMaxLength(200);
        b.Property(x => x.BillingCity).HasMaxLength(100);
        b.Property(x => x.BillingRegion).HasMaxLength(100);
        b.Property(x => x.BillingPostalCode).HasMaxLength(20);
        b.Property(x => x.BillingCountry).HasMaxLength(100);
        b.Property(x => x.ShippingAddressLine1).HasMaxLength(200);
        b.Property(x => x.ShippingAddressLine2).HasMaxLength(200);
        b.Property(x => x.ShippingCity).HasMaxLength(100);
        b.Property(x => x.ShippingRegion).HasMaxLength(100);
        b.Property(x => x.ShippingPostalCode).HasMaxLength(20);
        b.Property(x => x.ShippingCountry).HasMaxLength(100);
        b.Property(x => x.IsActive).HasDbDefault(true);
        b.HasIndex(x => x.Code).IsUnique();
        b.HasRowVersion();
    }
}
