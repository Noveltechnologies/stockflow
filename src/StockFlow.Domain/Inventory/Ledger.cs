using StockFlow.Domain.Catalog;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;

namespace StockFlow.Domain.Inventory;

/// <summary>
/// inventory.InventoryBalance — projection of the ledger per product and warehouse. Written ONLY by the posting
/// service (BR-INV-01, enforced by an architecture test).
/// </summary>
public class InventoryBalance : VersionedEntity
{
    public int InventoryBalanceId { get; set; }
    public int ProductId { get; set; }
    public Product? Product { get; set; }
    public int WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    public decimal QuantityOnHand { get; set; }
    public decimal QuantityReserved { get; set; }
    public long? LastTransactionId { get; set; }
    public DateTime LastUpdatedAt { get; set; }

    public decimal QuantityAvailable => QuantityOnHand - QuantityReserved;
}

/// <summary>inventory.StockPosting — one per posted (or reversed) source document. Insert-only.</summary>
public class StockPosting : ICreationAudited
{
    public long StockPostingId { get; set; }
    public PostingSourceType SourceType { get; set; }
    public int SourceId { get; set; }
    public bool IsReversal { get; set; }
    public long? ReversesPostingId { get; set; }
    public StockPosting? ReversesPosting { get; set; }
    public Guid IdempotencyKey { get; set; }
    public DateTime PostedAt { get; set; }
    public Guid PostedBy { get; set; }
    public List<StockTransaction> Transactions { get; set; } = [];
    public DateTime CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
}

/// <summary>inventory.StockTransaction — the ledger, source of truth for stock. Insert-only (BR-INV-06).</summary>
public class StockTransaction : ICreationAudited
{
    public long StockTransactionId { get; set; }
    public long StockPostingId { get; set; }
    public StockPosting? StockPosting { get; set; }
    public int ProductId { get; set; }
    public Product? Product { get; set; }
    public int WarehouseId { get; set; }
    public Warehouse? Warehouse { get; set; }
    public TransactionType TransactionType { get; set; }
    /// <summary>Signed: + in, − out; never 0.</summary>
    public decimal Quantity { get; set; }
    public decimal UnitCost { get; set; }
    public decimal BalanceAfter { get; set; }
    public PostingSourceType SourceType { get; set; }
    public int SourceId { get; set; }
    public int SourceLineId { get; set; }
    public long? ReversesTransactionId { get; set; }
    public StockTransaction? ReversesTransaction { get; set; }
    /// <summary>Posting time, UTC (no backdating, D2).</summary>
    public DateTime TransactionDate { get; set; }
    public DateTime CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
}
