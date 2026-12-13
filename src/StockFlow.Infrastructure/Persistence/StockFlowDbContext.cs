using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using StockFlow.Application.Abstractions;
using StockFlow.Application.Identity;
using StockFlow.Domain.Audit;
using StockFlow.Domain.Catalog;
using StockFlow.Domain.Identity;
using StockFlow.Domain.Inventory;
using StockFlow.Domain.Purchasing;
using StockFlow.Domain.Sales;
using StockFlow.Domain.Setup;

namespace StockFlow.Infrastructure.Persistence;

/// <summary>
/// The single EF Core context: 30 tables in 7 schemas (03-data-model.md) plus Identity's own tables.
/// Schema changes only through reviewed migrations in Persistence/Migrations.
/// </summary>
public sealed class StockFlowDbContext(DbContextOptions<StockFlowDbContext> options)
    : IdentityDbContext<ApplicationUser, ApplicationRole, Guid, IdentityUserClaim<Guid>, ApplicationUserRole,
        IdentityUserLogin<Guid>, IdentityRoleClaim<Guid>, IdentityUserToken<Guid>>(options), IStockFlowDbContext
{
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<UserWarehouseAccess> UserWarehouseAccesses => Set<UserWarehouseAccess>();
    public DbSet<CompanySetting> CompanySettings => Set<CompanySetting>();
    public DbSet<DocumentSequence> DocumentSequences => Set<DocumentSequence>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<UnitOfMeasure> UnitsOfMeasure => Set<UnitOfMeasure>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<InventoryBalance> InventoryBalances => Set<InventoryBalance>();
    public DbSet<StockPosting> StockPostings => Set<StockPosting>();
    public DbSet<StockTransaction> StockTransactions => Set<StockTransaction>();
    public DbSet<StockAdjustment> StockAdjustments => Set<StockAdjustment>();
    public DbSet<StockAdjustmentItem> StockAdjustmentItems => Set<StockAdjustmentItem>();
    public DbSet<StockTransfer> StockTransfers => Set<StockTransfer>();
    public DbSet<StockTransferItem> StockTransferItems => Set<StockTransferItem>();
    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<PurchaseOrderItem> PurchaseOrderItems => Set<PurchaseOrderItem>();
    public DbSet<GoodsReceipt> GoodsReceipts => Set<GoodsReceipt>();
    public DbSet<GoodsReceiptItem> GoodsReceiptItems => Set<GoodsReceiptItem>();
    public DbSet<SalesOrder> SalesOrders => Set<SalesOrder>();
    public DbSet<SalesOrderItem> SalesOrderItems => Set<SalesOrderItem>();
    public DbSet<SalesDispatch> SalesDispatches => Set<SalesDispatch>();
    public DbSet<SalesDispatchItem> SalesDispatchItems => Set<SalesDispatchItem>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder); // Identity model first, then our overrides.
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(StockFlowDbContext).Assembly);
        SeedData.Apply(modelBuilder);

        // No cascading deletes except header → lines (03-data-model "Foreign keys").
        foreach (var fk in modelBuilder.Model.GetEntityTypes().SelectMany(e => e.GetForeignKeys()))
        {
            if (!IsHeaderToLine(fk.DeclaringEntityType.ClrType, fk.PrincipalEntityType.ClrType))
                fk.DeleteBehavior = DeleteBehavior.Restrict;
        }
    }

    private static readonly HashSet<(Type Line, Type Header)> HeaderLines =
    [
        (typeof(PurchaseOrderItem), typeof(PurchaseOrder)),
        (typeof(GoodsReceiptItem), typeof(GoodsReceipt)),
        (typeof(SalesOrderItem), typeof(SalesOrder)),
        (typeof(SalesDispatchItem), typeof(SalesDispatch)),
        (typeof(StockAdjustmentItem), typeof(StockAdjustment)),
        (typeof(StockTransferItem), typeof(StockTransfer)),
    ];

    private static bool IsHeaderToLine(Type dependent, Type principal) => HeaderLines.Contains((dependent, principal));

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Quantities and prices decimal(18,4); amounts (18,2) and percentages (5,2) are set per column.
        configurationBuilder.Properties<decimal>().HavePrecision(18, 4);
        // All timestamps UTC datetime2(3) (BR-GEN-01); values read back are marked DateTimeKind.Utc.
        configurationBuilder.Properties<DateTime>().HaveColumnType("datetime2(3)").HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveColumnType("datetime2(3)").HaveConversion<UtcDateTimeConverter>();
    }
}

/// <summary>Stores DateTime as-is (callers pass UTC) and marks values read from the database as UTC.</summary>
public sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
    v => v.Kind == DateTimeKind.Local ? v.ToUniversalTime() : v,
    v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
