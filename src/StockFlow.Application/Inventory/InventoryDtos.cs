using StockFlow.Domain.Enums;

namespace StockFlow.Application.Inventory;

// ------------------------------------------------------------------ stock on hand (S-19, R01)

public enum StockGrouping
{
    /// <summary>One row per product and warehouse.</summary>
    Warehouse,
    /// <summary>One row per product; warehouses as child rows.</summary>
    Product,
}

/// <summary>Filters of GET /inventory/balances (S-19). Search may also come from PageRequest.Search.</summary>
public sealed record StockBalanceFilter
{
    public int? WarehouseId { get; init; }
    /// <summary>Category or parent category.</summary>
    public int? CategoryId { get; init; }
    /// <summary>SKU or name contains, or barcode equals.</summary>
    public string? Search { get; init; }
    public bool LowStockOnly { get; init; }
    /// <summary>Hide rows with nothing on hand and nothing incoming (default on).</summary>
    public bool HideZero { get; init; } = true;
    public StockGrouping GroupBy { get; init; } = StockGrouping.Warehouse;
}

/// <summary>
/// Stock on hand row. With <see cref="StockGrouping.Product"/> the warehouse fields are null, quantities are sums over
/// the filtered warehouses and <see cref="Warehouses"/> holds the per-warehouse rows.
/// </summary>
public sealed class StockBalanceListItemDto
{
    public int ProductId { get; init; }
    public string Sku { get; init; } = "";
    public string ProductName { get; init; } = "";
    public int CategoryId { get; init; }
    public string CategoryName { get; init; } = "";
    public string UnitCode { get; init; } = "";
    public int? WarehouseId { get; init; }
    public string? WarehouseCode { get; init; }
    public string? WarehouseName { get; init; }
    public decimal OnHand { get; init; }
    public decimal Reserved { get; init; }
    public decimal Available { get; init; }
    /// <summary>In transit to this warehouse (BR-INV-11).</summary>
    public decimal Incoming { get; init; }
    public decimal MinimumStock { get; init; }
    public decimal AverageCost { get; init; }
    /// <summary>On hand × average cost (BR-COST-06).</summary>
    public decimal Value { get; init; }
    /// <summary>BR-INV-10: minimum &gt; 0 and available &lt; minimum (product rows: any warehouse).</summary>
    public bool IsLowStock { get; init; }
    /// <summary>Minimum − available when low, else 0 (product rows: sum over low warehouses).</summary>
    public decimal Shortfall { get; init; }
    public int WarehouseCount { get; init; } = 1;
    public IReadOnlyList<StockBalanceListItemDto>? Warehouses { get; set; }
}

/// <summary>Footer totals for the filtered rows (all pages).</summary>
public sealed record StockBalanceTotalsDto(int Rows, decimal OnHand, decimal Reserved, decimal Available, decimal Incoming, decimal Value);

/// <summary>GET /inventory/balances/{productId}/{warehouseId}.</summary>
public sealed record StockBalanceDto(
    int ProductId, string Sku, string ProductName, string UnitCode, int WarehouseId, string WarehouseCode, string WarehouseName,
    decimal OnHand, decimal Reserved, decimal Available, decimal Incoming, decimal MinimumStock, decimal AverageCost, decimal Value,
    bool IsLowStock, decimal Shortfall, long? LastTransactionId, DateTime LastUpdatedAt);

// ------------------------------------------------------------------ low stock (S-21, R03)

public sealed record LowStockFilter
{
    public int? WarehouseId { get; init; }
    public int? CategoryId { get; init; }
    public string? Search { get; init; }
}

public sealed class LowStockItemDto
{
    public int ProductId { get; init; }
    public string Sku { get; init; } = "";
    public string ProductName { get; init; } = "";
    public string CategoryName { get; init; } = "";
    public string UnitCode { get; init; } = "";
    public int WarehouseId { get; init; }
    public string WarehouseName { get; init; } = "";
    public decimal OnHand { get; init; }
    public decimal Available { get; init; }
    public decimal MinimumStock { get; init; }
    public decimal Shortfall { get; init; }
    /// <summary>Ordered − received on POs in Approved / Partially Received for this product and warehouse.</summary>
    public decimal OpenPurchaseQuantity { get; init; }
}

// ------------------------------------------------------------------ in transit (S-22, R07)

public sealed record InTransitFilter
{
    /// <summary>Source or destination.</summary>
    public int? WarehouseId { get; init; }
    public int? SourceWarehouseId { get; init; }
    public int? DestinationWarehouseId { get; init; }
    public int? ProductId { get; init; }
    public string? Search { get; init; }
    /// <summary>Only rows more than 7 days in transit.</summary>
    public bool OverdueOnly { get; init; }
}

public sealed class InTransitItemDto
{
    public const int OverdueAfterDays = 7;

    public int StockTransferId { get; init; }
    public int StockTransferItemId { get; init; }
    public string TransferNumber { get; init; } = "";
    public DateTime DispatchedAt { get; init; }
    public int SourceWarehouseId { get; init; }
    public string SourceWarehouseName { get; init; } = "";
    public int DestinationWarehouseId { get; init; }
    public string DestinationWarehouseName { get; init; } = "";
    public int ProductId { get; init; }
    public string Sku { get; init; } = "";
    public string ProductName { get; init; } = "";
    public string UnitCode { get; init; } = "";
    public decimal QuantityDispatched { get; init; }
    public decimal? UnitCost { get; init; }
    /// <summary>Business days since dispatch.</summary>
    public int DaysInTransit { get; set; }
    /// <summary>More than 7 days in transit.</summary>
    public bool IsOverdue { get; set; }
}

// ------------------------------------------------------------------ ledger (S-20, R04)

public sealed record StockTransactionFilter
{
    /// <summary>Business dates, inclusive. Both empty → this month (business time zone) unless <see cref="AllDates"/>.</summary>
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public bool AllDates { get; init; }
    public int? WarehouseId { get; init; }
    public int? ProductId { get; init; }
    public TransactionType? TransactionType { get; init; }
    public Guid? UserId { get; init; }
    public PostingSourceType? SourceType { get; init; }
    public int? SourceId { get; init; }
    /// <summary>SKU, product name or document number.</summary>
    public string? Search { get; init; }
}

public sealed class StockTransactionListItemDto
{
    public long StockTransactionId { get; init; }
    public DateTime TransactionDate { get; init; }
    public PostingSourceType SourceType { get; init; }
    public int SourceId { get; init; }
    public string? DocumentNumber { get; init; }
    public TransactionType TransactionType { get; init; }
    public int ProductId { get; init; }
    public string Sku { get; init; } = "";
    public string ProductName { get; init; } = "";
    public string UnitCode { get; init; } = "";
    public int WarehouseId { get; init; }
    public string WarehouseName { get; init; } = "";
    /// <summary>Signed quantity.</summary>
    public decimal Quantity { get; init; }
    public decimal QuantityIn { get; init; }
    public decimal QuantityOut { get; init; }
    public decimal BalanceAfter { get; init; }
    public decimal UnitCost { get; init; }
    public Guid UserId { get; init; }
    public string? UserName { get; init; }
    /// <summary>Set on reversal rows: the original row ("Reversal of").</summary>
    public long? ReversesTransactionId { get; init; }
    public bool IsReversal { get; init; }
}

public sealed record StockTransactionDto(
    long StockTransactionId, long StockPostingId, DateTime TransactionDate, PostingSourceType SourceType, int SourceId, int SourceLineId,
    string? DocumentNumber, TransactionType TransactionType, int ProductId, string Sku, string ProductName, string UnitCode,
    int WarehouseId, string WarehouseName, decimal Quantity, decimal BalanceAfter, decimal UnitCost, Guid UserId, string? UserName,
    long? ReversesTransactionId, long? ReversedByTransactionId);

// ------------------------------------------------------------------ product detail (S-10 Stock / Movements tabs)

public sealed record ProductWarehouseStockDto(
    int WarehouseId, string WarehouseCode, string WarehouseName, bool HasBalance, decimal OnHand, decimal Reserved, decimal Available,
    decimal IncomingInTransit, decimal MinimumStock, bool IsLowStock, decimal Shortfall, decimal Value);

public sealed record ProductStockDto(
    int ProductId, string Sku, string ProductName, string UnitCode, decimal AverageCost, decimal MinimumStock,
    IReadOnlyList<ProductWarehouseStockDto> Warehouses,
    decimal TotalOnHand, decimal TotalReserved, decimal TotalAvailable, decimal TotalIncoming, decimal TotalValue);

public sealed record ProductOpenOrdersRowDto(
    int WarehouseId, string WarehouseName,
    // Ordered − received on POs in Approved / Partially Received.
    decimal OpenPurchaseQuantity,
    // Ordered − dispatched on SOs in Confirmed / Partially Dispatched.
    decimal OpenSalesQuantity,
    // Unfulfilled reservations on those SOs (BR-INV-09).
    decimal ReservedOnSalesOrders,
    // Dispatched on transfers In Transit to this warehouse.
    decimal InTransitIncoming,
    // Dispatched on transfers In Transit from this warehouse.
    decimal InTransitOutgoing);

public sealed record ProductOpenOrdersDto(int ProductId, IReadOnlyList<ProductOpenOrdersRowDto> Warehouses);

// ------------------------------------------------------------------ reconciliation (R12)

public sealed record ReconciliationFilter
{
    public int? WarehouseId { get; init; }
    public bool DifferencesOnly { get; init; }
    public string? Search { get; init; }
}

public sealed class ReconciliationRowDto
{
    public int ProductId { get; init; }
    public string Sku { get; init; } = "";
    public string ProductName { get; init; } = "";
    public int WarehouseId { get; init; }
    public string WarehouseName { get; init; } = "";
    public decimal BalanceOnHand { get; init; }
    public decimal LedgerSum { get; init; }
    /// <summary>Balance − ledger sum; must be 0 (BR-INV-08).</summary>
    public decimal Difference { get; init; }
}

public sealed record ReconciliationSummaryDto(int Checked, int Differences, DateTime CheckedAtUtc);

/// <summary>Result of the nightly reconciliation (M4-08).</summary>
public sealed record ReconciliationRunResult(
    DateTime RanAtUtc, int BalancesChecked, IReadOnlyList<ReconciliationRowDto> LedgerDifferences, IReadOnlyList<ReservationDifferenceDto> ReservationDifferences)
{
    public bool IsClean => LedgerDifferences.Count == 0 && ReservationDifferences.Count == 0;
}

/// <summary>Balance reserved vs Σ unfulfilled SO reservations (BR-INV-09).</summary>
public sealed record ReservationDifferenceDto(int ProductId, int WarehouseId, decimal BalanceReserved, decimal OrdersReserved);
