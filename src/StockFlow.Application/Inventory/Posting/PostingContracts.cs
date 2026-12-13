using StockFlow.Domain.Enums;

namespace StockFlow.Application.Inventory.Posting;

/// <summary>
/// One ledger line to post (docs/architecture/posting-engine.md). Quantity is signed: + into the warehouse, − out.
/// </summary>
public sealed record PostingLine
{
    /// <summary>Id of the document line (goods receipt item, dispatch item, adjustment item, transfer item).</summary>
    public required int SourceLineId { get; init; }

    public required int ProductId { get; init; }

    public required int WarehouseId { get; init; }

    public required TransactionType TransactionType { get; init; }

    /// <summary>Signed quantity, never 0: + for Opening Stock, Purchase Receipt, Adjustment Increase, Transfer In; − for the others.</summary>
    public required decimal Quantity { get; init; }

    /// <summary>
    /// Unit cost to record. Null = the product's current moving average cost at posting time (BR-COST-02: dispatches,
    /// adjustment decreases, transfer out, adjustment increases of products that already have an average).
    /// </summary>
    public decimal? UnitCost { get; init; }

    /// <summary>
    /// The line brings new cost and updates the product's average (BR-COST-01/04): purchase receipts, opening stock,
    /// adjustment increase of a product without an average (BR-ADJ-05). Needs Quantity &gt; 0 and <see cref="UnitCost"/>.
    /// </summary>
    public bool UpdatesAverageCost { get; init; }

    /// <summary>
    /// Sales dispatch: also lower InventoryBalance.QuantityReserved by the same quantity. The check becomes
    /// on hand ≥ q and reserved ≥ q instead of available ≥ q (BR-INV-04 exception, BR-SAL-05). Needs Quantity &lt; 0.
    /// The caller still checks and lowers the SO line's own reservation.
    /// </summary>
    public bool ConsumesReservation { get; init; }
}

/// <summary>Posts one source document (one StockPosting row, BR-INV-03).</summary>
public sealed record PostingRequest
{
    public required PostingSourceType SourceType { get; init; }

    /// <summary>Id of the goods receipt, sales dispatch, adjustment or transfer.</summary>
    public required int SourceId { get; init; }

    /// <summary>The request's Idempotency-Key; stored on StockPosting (unique).</summary>
    public required Guid IdempotencyKey { get; init; }

    /// <summary>Document number for the audit summary, e.g. "GRN-2026-00012" (optional).</summary>
    public string? DocumentNumber { get; init; }

    public required IReadOnlyList<PostingLine> Lines { get; init; }
}

/// <summary>Reverses the posting of a source document with exact offsetting rows (BR-INV-06).</summary>
public sealed record ReversalRequest
{
    public required PostingSourceType SourceType { get; init; }

    public required int SourceId { get; init; }

    public required Guid IdempotencyKey { get; init; }

    public string? DocumentNumber { get; init; }

    /// <summary>
    /// Dispatch reversal (BR-SAL-09): the quantity also goes back into InventoryBalance.QuantityReserved. The caller
    /// restores the SO lines' reservations. Only valid for rows that took stock out.
    /// </summary>
    public bool RestoreReservations { get; init; }
}

/// <summary>Result of a posting or reversal; identical on an idempotent replay.</summary>
public sealed record PostingResult
{
    public required long StockPostingId { get; init; }
    public required PostingSourceType SourceType { get; init; }
    public required int SourceId { get; init; }
    public required bool IsReversal { get; init; }
    public long? ReversesPostingId { get; init; }
    /// <summary>Posting time, UTC (= TransactionDate of every row).</summary>
    public required DateTime PostedAt { get; init; }
    /// <summary>Ledger rows in the order they were written (sorted by product, warehouse).</summary>
    public required IReadOnlyList<PostingLineResult> Lines { get; init; }

    public PostingLineResult LineFor(int sourceLineId) => Lines.First(l => l.SourceLineId == sourceLineId);
}

public sealed record PostingLineResult(
    long StockTransactionId,
    int SourceLineId,
    int ProductId,
    int WarehouseId,
    TransactionType TransactionType,
    decimal Quantity,
    decimal UnitCost,
    decimal BalanceAfter,
    long? ReversesTransactionId);

/// <summary>A reservation change for one SO line (quantity &gt; 0).</summary>
public sealed record ReservationLine(int ProductId, int WarehouseId, decimal Quantity, int? SourceLineId = null);

/// <summary>Balance of one product at one warehouse (zeros when no row exists yet).</summary>
public sealed record BalanceSnapshot(int ProductId, int WarehouseId, decimal OnHand, decimal Reserved)
{
    public decimal Available => OnHand - Reserved;
}

/// <summary>Product + warehouse key.</summary>
public readonly record struct StockKey(int ProductId, int WarehouseId);
