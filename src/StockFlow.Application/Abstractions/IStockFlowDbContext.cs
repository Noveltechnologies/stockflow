using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using StockFlow.Application.Identity;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Catalog;
using StockFlow.Domain.Identity;
using StockFlow.Domain.Inventory;
using StockFlow.Domain.Purchasing;
using StockFlow.Domain.Sales;
using StockFlow.Domain.Setup;

namespace StockFlow.Application.Abstractions;

/// <summary>
/// The application's view of the database. Services use this, never the concrete StockFlowDbContext.
/// Explicit transactions must run inside <see cref="TransactionExtensions.ExecuteInTransactionAsync{T}"/>
/// because SQL Server retry-on-failure is enabled.
/// </summary>
public interface IStockFlowDbContext
{
    // identity
    DbSet<ApplicationUser> Users { get; }
    DbSet<ApplicationRole> Roles { get; }
    DbSet<ApplicationUserRole> UserRoles { get; }
    DbSet<RolePermission> RolePermissions { get; }
    DbSet<UserWarehouseAccess> UserWarehouseAccesses { get; }

    // setup
    DbSet<CompanySetting> CompanySettings { get; }
    DbSet<DocumentSequence> DocumentSequences { get; }
    DbSet<IdempotencyRecord> IdempotencyRecords { get; }

    // catalog
    DbSet<Category> Categories { get; }
    DbSet<UnitOfMeasure> UnitsOfMeasure { get; }
    DbSet<Product> Products { get; }
    DbSet<Warehouse> Warehouses { get; }
    DbSet<Supplier> Suppliers { get; }
    DbSet<Customer> Customers { get; }

    // inventory (InventoryBalances/StockTransactions/StockPostings: written only under Application/Inventory/Posting, BR-INV-01)
    DbSet<InventoryBalance> InventoryBalances { get; }
    DbSet<StockPosting> StockPostings { get; }
    DbSet<StockTransaction> StockTransactions { get; }
    DbSet<StockAdjustment> StockAdjustments { get; }
    DbSet<StockAdjustmentItem> StockAdjustmentItems { get; }
    DbSet<StockTransfer> StockTransfers { get; }
    DbSet<StockTransferItem> StockTransferItems { get; }

    // purchasing
    DbSet<PurchaseOrder> PurchaseOrders { get; }
    DbSet<PurchaseOrderItem> PurchaseOrderItems { get; }
    DbSet<GoodsReceipt> GoodsReceipts { get; }
    DbSet<GoodsReceiptItem> GoodsReceiptItems { get; }

    // sales
    DbSet<SalesOrder> SalesOrders { get; }
    DbSet<SalesOrderItem> SalesOrderItems { get; }
    DbSet<SalesDispatch> SalesDispatches { get; }
    DbSet<SalesDispatchItem> SalesDispatchItems { get; }

    // audit (insert-only; use IAuditWriter)
    DbSet<AuditLog> AuditLogs { get; }

    DatabaseFacade Database { get; }
    ChangeTracker ChangeTracker { get; }
    EntityEntry<TEntity> Entry<TEntity>(TEntity entity) where TEntity : class;
    DbSet<TEntity> Set<TEntity>() where TEntity : class;
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

public static class TransactionExtensions
{
    /// <summary>
    /// Runs <paramref name="work"/> in one database transaction inside the EF execution strategy (retry-safe).
    /// The work must call SaveChangesAsync itself; the transaction commits when it returns and rolls back on any exception.
    /// </summary>
    public static Task<T> ExecuteInTransactionAsync<T>(this IStockFlowDbContext db, Func<CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default, System.Data.IsolationLevel isolation = System.Data.IsolationLevel.ReadCommitted)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(async ct =>
        {
            if (db.Database.CurrentTransaction is not null)
                return await work(ct); // already inside the caller's transaction
            await using var tx = await db.Database.BeginTransactionAsync(isolation, ct);
            try
            {
                var result = await work(ct);
                await tx.CommitAsync(ct);
                return result;
            }
            catch
            {
                await tx.RollbackAsync(CancellationToken.None);
                db.ChangeTracker.Clear();
                throw;
            }
        }, cancellationToken);
    }

    public static Task ExecuteInTransactionAsync(this IStockFlowDbContext db, Func<CancellationToken, Task> work,
        CancellationToken cancellationToken = default) =>
        db.ExecuteInTransactionAsync(async ct => { await work(ct); return true; }, cancellationToken);
}
