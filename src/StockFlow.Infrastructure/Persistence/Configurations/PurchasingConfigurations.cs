using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StockFlow.Domain.Purchasing;
using static StockFlow.Infrastructure.Persistence.Configurations.ConfigurationHelpers;

namespace StockFlow.Infrastructure.Persistence.Configurations;

internal sealed class PurchaseOrderConfiguration : IEntityTypeConfiguration<PurchaseOrder>
{
    public void Configure(EntityTypeBuilder<PurchaseOrder> b)
    {
        b.ToTable("PurchaseOrder", "purchasing", t =>
        {
            t.HasCheckConstraint("CK_PurchaseOrder_Status", EnumRange("Status", 1, 7));
            t.HasCheckConstraint("CK_PurchaseOrder_ExpectedDate", "[ExpectedDate] IS NULL OR [ExpectedDate] >= [OrderDate]");
        });
        b.HasKey(x => x.PurchaseOrderId);
        b.Property(x => x.PoNumber).Varchar(20);
        b.Property(x => x.OrderDate).HasColumnType("date");
        b.Property(x => x.ExpectedDate).HasColumnType("date");
        b.Property(x => x.SupplierReference).HasMaxLength(50);
        b.Property(x => x.SubTotal).Amount();
        b.Property(x => x.DiscountTotal).Amount();
        b.Property(x => x.TaxTotal).Amount();
        b.Property(x => x.GrandTotal).Amount();
        b.Property(x => x.Notes).HasMaxLength(1000);
        b.Property(x => x.IsAutoApproved).HasDbDefault(false);
        b.Property(x => x.RejectedReason).HasMaxLength(500);
        b.Property(x => x.CloseReason).HasMaxLength(500);
        b.Property(x => x.CancelReason).HasMaxLength(500);
        b.HasOne(x => x.Supplier).WithMany().HasForeignKey(x => x.SupplierId);
        b.HasOne(x => x.Warehouse).WithMany().HasForeignKey(x => x.WarehouseId);
        b.HasMany(x => x.Items).WithOne().HasForeignKey(i => i.PurchaseOrderId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.PoNumber).IsUnique();
        b.HasIndex(x => new { x.Status, x.WarehouseId });
        b.HasIndex(x => new { x.SupplierId, x.OrderDate });
        b.HasRowVersion();
    }
}

internal sealed class PurchaseOrderItemConfiguration : IEntityTypeConfiguration<PurchaseOrderItem>
{
    public void Configure(EntityTypeBuilder<PurchaseOrderItem> b)
    {
        b.ToTable("PurchaseOrderItem", "purchasing", t =>
        {
            t.HasCheckConstraint("CK_PurchaseOrderItem_QuantityOrdered", "[QuantityOrdered] > 0");
            t.HasCheckConstraint("CK_PurchaseOrderItem_QuantityReceived", "[QuantityReceived] >= 0");
            t.HasCheckConstraint("CK_PurchaseOrderItem_UnitPrice", "[UnitPrice] >= 0");
            t.HasCheckConstraint("CK_PurchaseOrderItem_DiscountPercent", "[DiscountPercent] BETWEEN 0 AND 100");
            t.HasCheckConstraint("CK_PurchaseOrderItem_TaxRatePercent", "[TaxRatePercent] BETWEEN 0 AND 100");
        });
        b.HasKey(x => x.PurchaseOrderItemId);
        b.Ignore(x => x.NetUnitPrice);
        b.Property(x => x.QuantityReceived).HasDbDefault(0m);
        b.Property(x => x.DiscountPercent).Percent();
        b.Property(x => x.TaxRatePercent).Percent();
        b.Property(x => x.GrossAmount).Amount();
        b.Property(x => x.DiscountAmount).Amount();
        b.Property(x => x.TaxAmount).Amount();
        b.Property(x => x.LineTotal).Amount();
        b.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId);
        b.HasIndex(x => new { x.PurchaseOrderId, x.ProductId }).IsUnique();
        b.HasIndex(x => new { x.PurchaseOrderId, x.LineNumber }).IsUnique();
    }
}

internal sealed class GoodsReceiptConfiguration : IEntityTypeConfiguration<GoodsReceipt>
{
    public void Configure(EntityTypeBuilder<GoodsReceipt> b)
    {
        b.ToTable("GoodsReceipt", "purchasing", t => t.HasCheckConstraint("CK_GoodsReceipt_Status", EnumRange("Status", 1, 3)));
        b.HasKey(x => x.GoodsReceiptId);
        b.Property(x => x.GrnNumber).Varchar(20);
        b.Property(x => x.SupplierDeliveryNote).HasMaxLength(50);
        b.Property(x => x.Notes).HasMaxLength(1000);
        b.Property(x => x.ReverseReason).HasMaxLength(500);
        b.HasOne(x => x.PurchaseOrder).WithMany().HasForeignKey(x => x.PurchaseOrderId);
        b.HasOne(x => x.Warehouse).WithMany().HasForeignKey(x => x.WarehouseId);
        b.HasMany(x => x.Items).WithOne().HasForeignKey(i => i.GoodsReceiptId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.GrnNumber).IsUnique();
        b.HasRowVersion();
    }
}

internal sealed class GoodsReceiptItemConfiguration : IEntityTypeConfiguration<GoodsReceiptItem>
{
    public void Configure(EntityTypeBuilder<GoodsReceiptItem> b)
    {
        b.ToTable("GoodsReceiptItem", "purchasing", t =>
        {
            t.HasCheckConstraint("CK_GoodsReceiptItem_QuantityReceived", "[QuantityReceived] > 0");
            t.HasCheckConstraint("CK_GoodsReceiptItem_UnitCost", "[UnitCost] >= 0");
        });
        b.HasKey(x => x.GoodsReceiptItemId);
        b.HasOne(x => x.PurchaseOrderItem).WithMany().HasForeignKey(x => x.PurchaseOrderItemId);
        b.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId);
        b.HasIndex(x => new { x.GoodsReceiptId, x.PurchaseOrderItemId }).IsUnique();
    }
}
