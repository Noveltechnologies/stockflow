using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application.Common;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Common;
using StockFlow.Domain.Inventory;

namespace StockFlow.Infrastructure.Persistence;

/// <summary>
/// Stamps the standard columns (CreatedAt/CreatedBy, ModifiedAt/ModifiedBy) on every save so callers cannot set
/// them, and refuses updates/deletes of insert-only tables (ledger, postings, audit log).
/// ICurrentUser is resolved lazily to avoid a DbContext ↔ CurrentUser construction cycle.
/// </summary>
public sealed class AuditableEntityInterceptor(IServiceProvider services, TimeProvider clock) : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Stamp(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Stamp(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private void Stamp(DbContext? context)
    {
        if (context is null) return;
        var utc = clock.GetUtcNow().UtcDateTime;
        var now = new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
        var user = services.GetService<ICurrentUser>()?.UserId ?? SystemUser.Id;

        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.Entity is StockTransaction or StockPosting or AuditLog && entry.State is EntityState.Modified or EntityState.Deleted)
                throw new InvalidOperationException($"{entry.Entity.GetType().Name} rows are insert-only (BR-INV-06, AUD-03).");

            switch (entry.Entity)
            {
                case IAuditable auditable when entry.State == EntityState.Added:
                    auditable.CreatedAt = now;
                    auditable.CreatedBy = user;
                    auditable.ModifiedAt = null;
                    auditable.ModifiedBy = null;
                    break;
                case IAuditable auditable when entry.State == EntityState.Modified:
                    entry.Property(nameof(IAuditable.CreatedAt)).IsModified = false;
                    entry.Property(nameof(IAuditable.CreatedBy)).IsModified = false;
                    auditable.ModifiedAt = now;
                    auditable.ModifiedBy = user;
                    break;
                case ICreationAudited created when entry.State == EntityState.Added:
                    created.CreatedAt = now;
                    created.CreatedBy = user;
                    break;
            }
        }
    }
}
