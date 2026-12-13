using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StockFlow.Domain.Inventory;
using static StockFlow.Infrastructure.Persistence.Configurations.ConfigurationHelpers;

namespace StockFlow.Infrastructure.Persistence.Configurations;

internal sealed class InventoryBalanceConfiguration : IEntityTypeConfiguration<InventoryBalance>
{
    public void Configure(EntityTypeBuilder<InventoryBalance> b)
    {
        b.ToTable("InventoryBalance", "inventory", t =>
        {
            t.HasCheckConstraint("CK_InventoryBalance_QuantityOnHand", "[QuantityOnHand] >= 0");
            t.HasCheckConstraint("CK_InventoryBalance_QuantityReserved", "[QuantityReserved] >= 0 AND [QuantityReserved] <= [QuantityOnHand]");
        });
        b.HasKey(x => x.InventoryBalanceId);
        b.Ignore(x => x.QuantityAvailable);
        b.Property(x => x.QuantityOnHand).HasDbDefault(0m);
        b.Property(x => x.QuantityReserved).HasDbDefault(0m);
        b.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId);
        b.HasOne(x => x.Warehouse).WithMany().HasForeignKey(x => x.WarehouseId);
        b.HasIndex(x => new { x.ProductId, x.WarehouseId }).IsUnique();
        b.HasIndex(x => x.WarehouseId).IncludeProperties(x => new { x.QuantityOnHand, x.QuantityReserved });
        b.HasRowVersion();
    }
}

internal sealed class StockPostingConfiguration : IEntityTypeConfiguration<StockPosting>
{
    public void Configure(EntityTypeBuilder<StockPosting> b)
    {
        b.ToTable("StockPosting", "inventory", t => t.HasCheckConstraint("CK_StockPosting_SourceType", EnumRange("SourceType", 1, 5)));
        b.HasKey(x => x.StockPostingId);
        b.HasOne(x => x.ReversesPosting).WithMany().HasForeignKey(x => x.ReversesPostingId);
        b.HasIndex(x => new { x.SourceType, x.SourceId, x.IsReversal }).IsUnique();
        b.HasIndex(x => x.ReversesPostingId).IsUnique().HasFilter("[ReversesPostingId] IS NOT NULL");
        b.HasIndex(x => x.IdempotencyKey).IsUnique();
    }
}

internal sealed class StockTransactionConfiguration : IEntityTypeConfiguration<StockTransaction>
{
    public void Configure(EntityTypeBuilder<StockTransaction> b)
    {
        b.ToTable("StockTransaction", "inventory", t =>
        {
            t.HasCheckConstraint("CK_StockTransaction_Quantity", "[Quantity] <> 0");
            t.HasCheckConstraint("CK_StockTransaction_TransactionType", EnumRange("TransactionType", 1, 9));
            t.HasCheckConstraint("CK_StockTransaction_SourceType", EnumRange("SourceType", 1, 5));
        });
        b.HasKey(x => x.StockTransactionId);
        b.HasOne(x => x.StockPosting).WithMany(x => x.Transactions).HasForeignKey(x => x.StockPostingId);
        b.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId);
        b.HasOne(x => x.Warehouse).WithMany().HasForeignKey(x => x.WarehouseId);
        b.HasOne(x => x.ReversesTransaction).WithMany().HasForeignKey(x => x.ReversesTransactionId);
        b.HasIndex(x => x.ReversesTransactionId).IsUnique().HasFilter("[ReversesTransactionId] IS NOT NULL");
        b.HasIndex(x => new { x.ProductId, x.WarehouseId, x.TransactionDate }).IncludeProperties(x => new { x.Quantity, x.UnitCost });
        b.HasIndex(x => x.TransactionDate).IncludeProperties(x => new { x.ProductId, x.WarehouseId, x.TransactionType, x.Quantity });
        b.HasIndex(x => new { x.SourceType, x.SourceId });
    }
}

internal sealed class StockAdjustmentConfiguration : IEntityTypeConfiguration<StockAdjustment>
{
    public void Configure(EntityTypeBuilder<StockAdjustment> b)
    {
        b.ToTable("StockAdjustment", "inventory", t =>
        {
            t.HasCheckConstraint("CK_StockAdjustment_Status", EnumRange("Status", 1, 5));
            t.HasCheckConstraint("CK_StockAdjustment_Reason", EnumRange("Reason", 1, 9));
        });
        b.HasKey(x => x.StockAdjustmentId);
        b.Property(x => x.AdjustmentNumber).Varchar(20);
        b.Property(x => x.Notes).HasMaxLength(1000);
        b.Property(x => x.RejectedReason).HasMaxLength(500);
        b.Property(x => x.ReverseReason).HasMaxLength(500);
        b.HasOne(x => x.Warehouse).WithMany().HasForeignKey(x => x.WarehouseId);
        b.HasMany(x => x.Items).WithOne().HasForeignKey(i => i.StockAdjustmentId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.AdjustmentNumber).IsUnique();
        b.HasIndex(x => new { x.Status, x.WarehouseId });
        b.HasRowVersion();
    }
}

internal sealed class StockAdjustmentItemConfiguration : IEntityTypeConfiguration<StockAdjustmentItem>
{
    public void Configure(EntityTypeBuilder<StockAdjustmentItem> b)
    {
        b.ToTable("StockAdjustmentItem", "inventory", t =>
        {
            t.HasCheckConstraint("CK_StockAdjustmentItem_Mode", EnumRange("Mode", 1, 2));
            t.HasCheckConstraint("CK_StockAdjustmentItem_CountedQuantity", "[CountedQuantity] IS NULL OR [CountedQuantity] >= 0");
            t.HasCheckConstraint("CK_StockAdjustmentItem_QuantityChange", "[QuantityChange] IS NULL OR [QuantityChange] <> 0");
            t.HasCheckConstraint("CK_StockAdjustmentItem_ModeValue", "([Mode] = 1 AND [CountedQuantity] IS NOT NULL) OR ([Mode] = 2 AND [QuantityChange] IS NOT NULL)");
            t.HasCheckConstraint("CK_StockAdjustmentItem_UnitCost", "[UnitCost] IS NULL OR [UnitCost] >= 0");
        });
        b.HasKey(x => x.StockAdjustmentItemId);
        b.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId);
        b.HasIndex(x => new { x.StockAdjustmentId, x.ProductId }).IsUnique();
    }
}

internal sealed class StockTransferConfiguration : IEntityTypeConfiguration<StockTransfer>
{
    public void Configure(EntityTypeBuilder<StockTransfer> b)
    {
        b.ToTable("StockTransfer", "inventory", t =>
        {
            t.HasCheckConstraint("CK_StockTransfer_Status", EnumRange("Status", 1, 7));
            t.HasCheckConstraint("CK_StockTransfer_DifferentWarehouses", "[DestinationWarehouseId] <> [SourceWarehouseId]");
        });
        b.HasKey(x => x.StockTransferId);
        b.Property(x => x.TransferNumber).Varchar(20);
        b.Property(x => x.Notes).HasMaxLength(1000);
        b.Property(x => x.RejectedReason).HasMaxLength(500);
        b.Property(x => x.CancelReason).HasMaxLength(500);
        b.HasOne(x => x.SourceWarehouse).WithMany().HasForeignKey(x => x.SourceWarehouseId);
        b.HasOne(x => x.DestinationWarehouse).WithMany().HasForeignKey(x => x.DestinationWarehouseId);
        b.HasMany(x => x.Items).WithOne().HasForeignKey(i => i.StockTransferId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.TransferNumber).IsUnique();
        b.HasIndex(x => new { x.Status, x.SourceWarehouseId });
        b.HasIndex(x => new { x.Status, x.DestinationWarehouseId });
        b.HasRowVersion();
    }
}

internal sealed class StockTransferItemConfiguration : IEntityTypeConfiguration<StockTransferItem>
{
    public void Configure(EntityTypeBuilder<StockTransferItem> b)
    {
        b.ToTable("StockTransferItem", "inventory", t =>
        {
            t.HasCheckConstraint("CK_StockTransferItem_QuantityRequested", "[QuantityRequested] > 0");
            t.HasCheckConstraint("CK_StockTransferItem_Quantities", "[QuantityReceived] >= 0 AND [QuantityReceived] <= [QuantityDispatched] AND [QuantityDispatched] <= [QuantityRequested]");
            t.HasCheckConstraint("CK_StockTransferItem_UnitCost", "[UnitCost] IS NULL OR [UnitCost] >= 0");
        });
        b.HasKey(x => x.StockTransferItemId);
        b.Ignore(x => x.Variance);
        b.Property(x => x.QuantityDispatched).HasDbDefault(0m);
        b.Property(x => x.QuantityReceived).HasDbDefault(0m);
        b.Property(x => x.VarianceReason).HasMaxLength(500);
        b.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId);
        b.HasIndex(x => new { x.StockTransferId, x.ProductId }).IsUnique();
    }
}
