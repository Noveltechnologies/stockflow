using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Setup;

namespace StockFlow.Infrastructure.Persistence.Configurations;

internal sealed class CompanySettingConfiguration : IEntityTypeConfiguration<CompanySetting>
{
    public void Configure(EntityTypeBuilder<CompanySetting> b)
    {
        b.ToTable("CompanySetting", "setup", t =>
        {
            t.HasCheckConstraint("CK_CompanySetting_Singleton", "[Id] = 1");
            t.HasCheckConstraint("CK_CompanySetting_ReceiptTolerancePercent", "[ReceiptTolerancePercent] BETWEEN 0 AND 50");
            t.HasCheckConstraint("CK_CompanySetting_DefaultTaxRatePercent", "[DefaultTaxRatePercent] BETWEEN 0 AND 100");
            t.HasCheckConstraint("CK_CompanySetting_Thresholds", "[PoApprovalThreshold] >= 0 AND [AdjustmentApprovalThreshold] >= 0");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.CompanyName).HasMaxLength(200);
        b.Property(x => x.CurrencyCode).HasMaxLength(3).IsFixedLength().IsUnicode(false);
        b.Property(x => x.BusinessTimeZone).Varchar(64);
        b.Property(x => x.PoApprovalThreshold).Amount().HasDbDefault(5000m);
        b.Property(x => x.AdjustmentApprovalThreshold).Amount().HasDbDefault(1000m);
        b.Property(x => x.ReceiptTolerancePercent).Percent().HasDbDefault(0m);
        b.Property(x => x.DefaultTaxRatePercent).Percent().HasDbDefault(0m);
        b.Property(x => x.LowStockDigestEnabled).HasDbDefault(false);
        b.Property(x => x.LowStockDigestTime).HasColumnType("time(0)").HasDbDefault(new TimeOnly(7, 0));
        b.Property(x => x.LowStockDigestRecipients).HasMaxLength(1000);
        b.Property(x => x.LogoBlobPath).HasMaxLength(400);
        b.HasRowVersion();
    }
}

internal sealed class DocumentSequenceConfiguration : IEntityTypeConfiguration<DocumentSequence>
{
    public void Configure(EntityTypeBuilder<DocumentSequence> b)
    {
        b.ToTable("DocumentSequence", "setup", t =>
        {
            t.HasCheckConstraint("CK_DocumentSequence_DocumentType", "[DocumentType] IN ('PO','SO','GRN','DSP','TRF','ADJ')");
            t.HasCheckConstraint("CK_DocumentSequence_NextNumber", "[NextNumber] >= 1");
        });
        b.HasKey(x => new { x.DocumentType, x.Year });
        b.Property(x => x.DocumentType)
            .HasConversion(v => v.ToString(), v => Enum.Parse<DocumentType>(v.Trim()))
            .HasMaxLength(3).IsFixedLength().IsUnicode(false);
        b.Property(x => x.NextNumber).HasDbDefault(1);
        b.HasRowVersion();
    }
}

internal sealed class IdempotencyRecordConfiguration : IEntityTypeConfiguration<IdempotencyRecord>
{
    public void Configure(EntityTypeBuilder<IdempotencyRecord> b)
    {
        b.ToTable("IdempotencyRecord", "setup");
        b.HasKey(x => x.IdempotencyKey);
        b.Property(x => x.IdempotencyKey).ValueGeneratedNever();
        b.Property(x => x.Endpoint).Varchar(200);
        b.Property(x => x.RequestHash).HasMaxLength(64).IsFixedLength().IsUnicode(false);
        b.Property(x => x.ResponseBody).HasColumnType("nvarchar(max)");
        b.HasIndex(x => x.CreatedAt);
    }
}
