using StockFlow.Domain.Enums;

namespace StockFlow.Application.Inventory.Posting;

/// <summary>
/// The stock posting engine: the ONLY code that writes StockPosting, StockTransaction and InventoryBalance rows,
/// including QuantityReserved, and Product.AverageCost / HasTransactions (BR-INV-01).
/// Document services call it inside their own unit of work (normally <see cref="IPostingUnitOfWork.RunAsync{T}"/>):
/// every method joins the caller's open transaction and never commits on its own when one is open.
/// See docs/architecture/posting-engine.md.
/// </summary>
public interface IPostingService
{
    /// <summary>
    /// Posts a document: one StockPosting, one ledger row per line, balance and average-cost updates, audit entry.
    /// Errors: 409 already_posted (document posted before with another key, AT-06); 422 insufficient_stock listing
    /// every short line (BR-INV-04); 422 inactive_reference (BR-INV-05); 422 idempotency_mismatch (key used for
    /// another document); 400 validation_failed (malformed lines). The same key for the same document returns the
    /// stored result without posting again (AT-05).
    /// </summary>
    Task<PostingResult> PostAsync(PostingRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reverses the document's posting once (BR-INV-06): offsetting rows with the same type, negated quantity, the
    /// original unit cost and ReversesTransactionId. Decreases must satisfy BR-INV-04 (AT-12). Reversed purchase
    /// receipts / opening stock take their cost out of the average (BR-COST-05). Errors: 422 invalid_transition
    /// when nothing was posted; 409 already_posted when already reversed; plus those of <see cref="PostAsync"/>.
    /// </summary>
    Task<PostingResult> ReverseAsync(ReversalRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reserves stock for SO lines, all or nothing (BR-SAL-03, BR-INV-09): each line needs available ≥ quantity.
    /// Any short line → 422 insufficient_stock whose details list EVERY short line (AT-03) and nothing stays
    /// reserved. Changes QuantityReserved only; no ledger rows.
    /// </summary>
    Task ReserveAsync(IReadOnlyList<ReservationLine> lines, CancellationToken cancellationToken = default);

    /// <summary>Releases reservations (SO cancel / short-close, BR-SAL-07/08). Changes QuantityReserved only.</summary>
    Task ReleaseAsync(IReadOnlyList<ReservationLine> lines, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads balances with an update lock held until the caller's transaction ends (requires an open transaction),
    /// e.g. counted adjustments compute "counted − on hand at that moment" (BR-ADJ-02). Missing rows → zeros.
    /// </summary>
    Task<IReadOnlyDictionary<StockKey, BalanceSnapshot>> LockBalancesAsync(IEnumerable<StockKey> keys, CancellationToken cancellationToken = default);

    /// <summary>The posting (or reversal) of a document, or null.</summary>
    Task<PostingResult?> FindPostingAsync(PostingSourceType sourceType, int sourceId, bool isReversal = false, CancellationToken cancellationToken = default);
}

/// <summary>
/// The outermost unit of work of a stock-changing action: one transaction, Idempotency-Key replay, deadlock /
/// timeout retry (up to 3 times with the same key, then 503 unavailable). Document services wrap their whole
/// action in it and call <see cref="IPostingService"/> inside.
/// </summary>
public interface IPostingUnitOfWork
{
    /// <summary>
    /// Runs <paramref name="work"/> in one transaction. If <paramref name="idempotencyKey"/> was already used with
    /// the same endpoint, user and <paramref name="requestHash"/>, returns the stored result without running it;
    /// a different hash/endpoint/user → 422 idempotency_mismatch. Otherwise runs the work, stores its result as
    /// the idempotent response (same transaction) and commits. <paramref name="work"/> may run more than once
    /// (deadlock retry): load everything inside it, change nothing outside the database.
    /// </summary>
    /// <param name="endpoint">Stable action name, e.g. "goods-receipts/post" (≤ 200 chars).</param>
    /// <param name="requestHash"><c>IdempotencyService.ComputeHash(new { id, body })</c>: see posting-engine.md.</param>
    Task<T> RunAsync<T>(Guid idempotencyKey, string endpoint, string requestHash, Func<CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default);
}

/// <summary>Test seam (AT-07): called inside the posting transaction after the ledger rows are written. Not registered in production.</summary>
public interface IPostingFaultInjector
{
    Task AfterLedgerInsertAsync(long stockPostingId, CancellationToken cancellationToken);
}
