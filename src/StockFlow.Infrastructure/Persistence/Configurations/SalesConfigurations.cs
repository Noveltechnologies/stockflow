using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StockFlow.Domain.Sales;
using static StockFlow.Infrastructure.Persistence.Configurations.ConfigurationHelpers;

namespace StockFlow.Infrastructure.Persistence.Configurations;

internal sealed class SalesOrderConfiguration : IEntityTypeConfiguration<SalesOrder>
{
    public void Configure(EntityTypeBuilder<SalesOrder> b)
    {
        b.ToTable("SalesOrder", "sales", t =>
        {
            t.HasCheckConstraint("CK_SalesOrder_Status", EnumRange("Status", 1, 6));
            t.HasCheckConstraint("CK_SalesOrder_RequestedDate", "[RequestedDate] IS NULL OR [RequestedDate] >= [OrderDate]");
        });
        b.HasKey(x => x.SalesOrderId);
        b.Property(x => x.SoNumber).Varchar(20);
        b.Property(x => x.OrderDate).HasColumnType("date");
        b.Property(x => x.RequestedDate).HasColumnType("date");
        b.Property(x => x.CustomerReference).HasMaxLength(50);
        b.Property(x => x.ShipAddressLine1).HasMaxLength(200);
        b.Property(x => x.ShipAddressLine2).HasMaxLength(200);
        b.Property(x => x.ShipCity).HasMaxLength(100);
        b.Property(x => x.ShipRegion).HasMaxLength(100);
        b.Property(x => x.ShipPostalCode).HasMaxLength(20);
        b.Property(x => x.ShipCountry).HasMaxLength(100);
        b.Property(x => x.SubTotal).Amount();
        b.Property(x => x.DiscountTotal).Amount();
        b.Property(x => x.TaxTotal).Amount();
        b.Property(x => x.GrandTotal).Amount();
        b.Property(x => x.Notes).HasMaxLength(1000);
        b.Property(x => x.CloseReason).HasMaxLength(500);
        b.Property(x => x.CancelReason).HasMaxLength(500);
        b.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId);
        b.HasOne(x => x.Warehouse).WithMany().HasForeignKey(x => x.WarehouseId);
        b.HasMany(x => x.Items).WithOne().HasForeignKey(i => i.SalesOrderId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.SoNumber).IsUnique();
        b.HasIndex(x => new { x.Status, x.WarehouseId });
        b.HasIndex(x => new { x.CustomerId, x.OrderDate });
        b.HasRowVersion();
    }
}

internal sealed class SalesOrderItemConfiguration : IEntityTypeConfiguration<SalesOrderItem>
{
    public void Configure(EntityTypeBuilder<SalesOrderItem> b)
    {
        b.ToTable("SalesOrderItem", "sales", t =>
        {
            t.HasCheckConstraint("CK_SalesOrderItem_QuantityOrdered", "[QuantityOrdered] > 0");
            t.HasCheckConstraint("CK_SalesOrderItem_Quantities", "[QuantityReserved] >= 0 AND [QuantityDispatched] >= 0 AND [QuantityReserved] + [QuantityDispatched] <= [QuantityOrdered]");
            t.HasCheckConstraint("CK_SalesOrderItem_UnitPrice", "[UnitPrice] >= 0");
            t.HasCheckConstraint("CK_SalesOrderItem_DiscountPercent", "[DiscountPercent] BETWEEN 0 AND 100");
            t.HasCheckConstraint("CK_SalesOrderItem_TaxRatePercent", "[TaxRatePercent] BETWEEN 0 AND 100");
        });
        b.HasKey(x => x.SalesOrderItemId);
        b.Property(x => x.QuantityReserved).HasDbDefault(0m);
        b.Property(x => x.QuantityDispatched).HasDbDefault(0m);
        b.Property(x => x.DiscountPercent).Percent();
        b.Property(x => x.TaxRatePercent).Percent();
        b.Property(x => x.GrossAmount).Amount();
        b.Property(x => x.DiscountAmount).Amount();
        b.Property(x => x.TaxAmount).Amount();
        b.Property(x => x.LineTotal).Amount();
        b.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId);
        b.HasIndex(x => new { x.SalesOrderId, x.ProductId }).IsUnique();
        b.HasIndex(x => new { x.SalesOrderId, x.LineNumber }).IsUnique();
    }
}

internal sealed class SalesDispatchConfiguration : IEntityTypeConfiguration<SalesDispatch>
{
    public void Configure(EntityTypeBuilder<SalesDispatch> b)
    {
        b.ToTable("SalesDispatch", "sales", t => t.HasCheckConstraint("CK_SalesDispatch_Status", EnumRange("Status", 1, 3)));
        b.HasKey(x => x.SalesDispatchId);
        b.Property(x => x.DispatchNumber).Varchar(20);
        b.Property(x => x.CarrierReference).HasMaxLength(100);
        b.Property(x => x.Notes).HasMaxLength(1000);
        b.Property(x => x.ReverseReason).HasMaxLength(500);
        b.HasOne(x => x.SalesOrder).WithMany().HasForeignKey(x => x.SalesOrderId);
        b.HasOne(x => x.Warehouse).WithMany().HasForeignKey(x => x.WarehouseId);
        b.HasMany(x => x.Items).WithOne().HasForeignKey(i => i.SalesDispatchId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.DispatchNumber).IsUnique();
        b.HasRowVersion();
    }
}

internal sealed class SalesDispatchItemConfiguration : IEntityTypeConfiguration<SalesDispatchItem>
{
    public void Configure(EntityTypeBuilder<SalesDispatchItem> b)
    {
        b.ToTable("SalesDispatchItem", "sales", t =>
        {
            t.HasCheckConstraint("CK_SalesDispatchItem_QuantityDispatched", "[QuantityDispatched] > 0");
            t.HasCheckConstraint("CK_SalesDispatchItem_UnitCost", "[UnitCost] >= 0");
        });
        b.HasKey(x => x.SalesDispatchItemId);
        b.HasOne(x => x.SalesOrderItem).WithMany().HasForeignKey(x => x.SalesOrderItemId);
        b.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId);
        b.HasIndex(x => new { x.SalesDispatchId, x.SalesOrderItemId }).IsUnique();
    }
}
