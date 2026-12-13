using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StockFlow.Domain.Audit;

namespace StockFlow.Infrastructure.Persistence.Configurations;

internal sealed class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> b)
    {
        b.ToTable("AuditLog", "audit");
        b.HasKey(x => x.AuditLogId);
        b.Property(x => x.UserName).HasMaxLength(256);
        b.Property(x => x.Action).Varchar(40);
        b.Property(x => x.EntityType).Varchar(100);
        b.Property(x => x.EntityId).Varchar(50);
        b.Property(x => x.Summary).HasMaxLength(500);
        b.Property(x => x.ChangesJson).HasColumnType("nvarchar(max)");
        b.Property(x => x.IpAddress).Varchar(45);
        b.Property(x => x.CorrelationId).Varchar(64);
        b.HasIndex(x => x.OccurredAt);
        b.HasIndex(x => new { x.EntityType, x.EntityId });
        b.HasIndex(x => new { x.UserId, x.OccurredAt });
    }
}
