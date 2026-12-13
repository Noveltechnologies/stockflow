# Stock posting engine

The posting engine (`src/StockFlow.Application/Inventory/Posting/`) is the **only** code that writes
`inventory.StockTransaction`, `inventory.StockPosting` and `inventory.InventoryBalance` (including
`QuantityReserved`) and the only code that changes `Product.AverageCost`. The architecture test fails the build
if any other file writes those tables. Document services (goods receipts, dispatches, adjustments, transfers,
sales orders) call it; they never touch balances themselves.

## API

```csharp
public interface IPostingService
{
    Task<PostingResult> PostAsync(PostingRequest request, CancellationToken cancellationToken = default);
    Task<PostingResult> ReverseAsync(ReversalRequest request, CancellationToken cancellationToken = default);
    Task ReserveAsync(IReadOnlyList<ReservationLine> lines, CancellationToken cancellationToken = default);
    Task ReleaseAsync(IReadOnlyList<ReservationLine> lines, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<StockKey, BalanceSnapshot>> LockBalancesAsync(IEnumerable<StockKey> keys, CancellationToken cancellationToken = default);
    Task<PostingResult?> FindPostingAsync(PostingSourceType sourceType, int sourceId, bool isReversal = false, CancellationToken cancellationToken = default);
}

public interface IPostingUnitOfWork
{
    Task<T> RunAsync<T>(Guid idempotencyKey, string endpoint, string requestHash,
        Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken = default);
}
```

| Type | Meaning |
|---|---|
| `PostingRequest` | `SourceType`, `SourceId`, `IdempotencyKey`, optional `DocumentNumber`, `Lines` |
| `PostingLine` | `SourceLineId`, `ProductId`, `WarehouseId`, `TransactionType`, signed `Quantity` (+ in, − out), `UnitCost` (null = current average), `UpdatesAverageCost` (GR / opening stock), `ConsumesReservation` (sales dispatch) |
| `ReversalRequest` | `SourceType`, `SourceId`, `IdempotencyKey`, `RestoreReservations` (re-reserve what a dispatch consumed) |
| `PostingResult` | `StockPostingId`, `PostedAt`, `Lines` (`StockTransactionId`, `UnitCost`, `BalanceAfter`, …), `LineFor(sourceLineId)` |
| `ReservationLine` | `ProductId`, `WarehouseId`, positive `Quantity`, optional `SourceLineId` (used in `insufficient_stock` field names) |

Allowed transaction types per source: GoodsReceipt → PurchaseReceipt; SalesDispatch → SalesDispatch;
StockAdjustment → OpeningStock / AdjustmentIncrease / AdjustmentDecrease; TransferDispatch → TransferOut;
TransferReceipt → TransferIn.

## Algorithm (PostAsync)

1. Validate the request (`validation_failed`, field names `lines[i].x`).
2. Join or open a transaction (`ExecuteInTransactionAsync`; SQL Server retry strategy retries deadlocks 1205).
3. Replay: a `StockPosting` with the same `IdempotencyKey` returns the stored result (rebuilt from the ledger);
   same key for a different document → `idempotency_mismatch`.
4. Load products and warehouses: missing → `validation_failed`, inactive → `inactive_reference`.
5. Insert the `StockPosting` header. The unique index on (SourceType, SourceId, IsReversal) makes a second post
   of the same document fail with `already_posted` (BR-INV-07), also under concurrency.
6. Lock in a fixed order (ProductId, WarehouseId): `UPDLOCK` on the product row when the line changes the average.
7. Per line: unit cost = line cost or current average; inbound GR / opening stock recompute the moving average from
   total on hand (BR-COST-01/02, reversal BR-COST-04/05).
8. Conditional set-based `UPDATE … OUTPUT` on the balance: `OnHand+q ≥ 0`, `Reserved+r ≥ 0`, `Available ≥ 0`
   (BR-INV-04/05). A missing row is inserted for inbound lines. **Every** short line is collected and thrown once as
   `insufficient_stock` (lines with available/requested); nothing is written.
9. Insert ledger rows with `BalanceAfter`, write one audit entry, `SaveChanges`, update `LastTransactionId`.

Reversal writes offsetting rows (same type, opposite sign, original unit cost, `ReversesTransactionId`) and a
reversal posting; a document can be reversed once (`already_posted`), and only after it was posted
(`invalid_transition`). Reversing an outbound line can fail with `insufficient_stock` only for inbound originals
whose stock was already used (BR-INV-06).

`ReserveAsync` checks `Available ≥ q` per (product, warehouse); if any line is short, all applied lines are rolled
back and `insufficient_stock` lists every short line. `ReleaseAsync` decreases `QuantityReserved` (never below 0).

## Transaction and idempotency contract

* The engine **joins the caller's transaction** and calls `SaveChanges` itself — the caller's pending changes to
  the document (status, posted-at, line quantities) are saved in the same transaction. Call the engine **inside**
  `IPostingUnitOfWork.RunAsync` so the document change, ledger rows and idempotency record commit or roll back
  together (AT-07).
* `RunAsync` stores the result under the client's `Idempotency-Key` (`IdempotencyRecord`); a retry with the same
  key and hash returns the stored result without posting again (AT-05). A concurrent duplicate that loses the race
  replays the winner's response. Deadlocks/timeouts that survive the retries become `503 unavailable`.
* **Request hash convention**: `IdempotencyService.ComputeHash(new { id, request.RowVersion, request.Lines })` —
  hash the route id plus the request body the client sent (not server-computed values). The endpoint string is the
  route template with the id, e.g. `POST /api/v1/goods-receipts/{id}/post`.
* Document services must **not** keep tracked `Product` entities when calling the engine — the engine updates
  `AverageCost` and the product row version with raw SQL.
* Never call `LockBalancesAsync` outside a transaction (it throws). Use it to read current balances with update
  locks when the document service needs them for its own checks (e.g. partial dispatch amounts).
* Sales order reservation **quantities on the order lines** (`SalesOrderItem.QuantityReserved`) are maintained by
  the sales service; the engine only maintains `InventoryBalance.QuantityReserved`.

## How each document calls it

Common shape (in a document service):

```csharp
return await unitOfWork.RunAsync(idempotencyKey, $"POST /api/v1/goods-receipts/{id}/post",
    IdempotencyService.ComputeHash(new { id, request.RowVersion }), async ct =>
{
    var grn = await db.GoodsReceipts.Include(g => g.Items).FirstOrNotFoundAsync(g => g.GoodsReceiptId == id, ct);
    grn.EnsureStatus(GoodsReceiptStatus.Draft);            // invalid_transition
    grn.Status = GoodsReceiptStatus.Posted;               // saved by the engine's SaveChanges
    var result = await posting.PostAsync(new PostingRequest { ... }, ct);
    return ToDto(grn, result);
}, cancellationToken);
```

**Goods receipt post** — inbound at PO price, updates average:

```csharp
Lines = grn.Items.Select(i => new PostingLine {
    SourceLineId = i.GoodsReceiptItemId, ProductId = i.ProductId, WarehouseId = grn.WarehouseId,
    TransactionType = TransactionType.PurchaseReceipt, Quantity = i.QuantityReceived,
    UnitCost = i.UnitCost, UpdatesAverageCost = true }).ToList()
```

**Sales dispatch post** — outbound at current average, consumes the order's reservation; the sales service then
lowers `SalesOrderItem.QuantityReserved` and raises `QuantityDispatched`:

```csharp
new PostingLine { SourceLineId = line.SalesDispatchItemId, ProductId = line.ProductId, WarehouseId = order.WarehouseId,
    TransactionType = TransactionType.SalesDispatch, Quantity = -line.Quantity, ConsumesReservation = true }
```

**Adjustment submit / approve** — submit changes no stock. Approve (or submit when no approval is needed) posts:
`OpeningStock` (+qty, `UnitCost` = entered cost, `UpdatesAverageCost = true`), `AdjustmentIncrease` (+qty,
`UnitCost` null → average) or `AdjustmentDecrease` (−qty). Source type `StockAdjustment`.

**Transfer dispatch / receive** — dispatch posts `TransferOut` (−qty, source warehouse, source type
`TransferDispatch`, source id = transfer id); receive posts `TransferIn` (+qty, destination, source type
`TransferReceipt`, `UnitCost` = the dispatch line's `UnitCost` from `FindPostingAsync(TransferDispatch, id)`).

**Sales order confirm / cancel / close** — confirm: `ReserveAsync(lines)` then set `SalesOrderItem.QuantityReserved`.
Cancel/close: `ReleaseAsync` with the remaining reserved quantity of each line, then set it to 0. Both inside `RunAsync`.

**Reversals** —

```csharp
await posting.ReverseAsync(new ReversalRequest {
    SourceType = PostingSourceType.SalesDispatch, SourceId = dispatch.SalesDispatchId,
    IdempotencyKey = idempotencyKey, RestoreReservations = true }, ct);   // dispatch: give the reservation back
```

GR / adjustment / transfer reversals use `RestoreReservations = false`. A transfer that was received must have its
receipt reversed before its dispatch.

## Errors

`validation_failed`, `inactive_reference`, `insufficient_stock` (all short lines, `details` per line),
`already_posted`, `invalid_transition` (reversal of an unposted document), `idempotency_mismatch`, `unavailable`.

## Fault injection (tests)

`IPostingFaultInjector.AfterLedgerInsertAsync(stockPostingId, ct)` runs after the ledger insert and before commit.
Tests construct `PostingService` with a throwing injector to prove full rollback (AT-07). No production registration.

## Reconciliation

`IReconciliationJobService.RunAsync` compares each balance with the ledger sum and the reserved quantity with
open sales order reservations. `ReconciliationBackgroundService` runs it nightly
(`Inventory:Reconciliation:RunAt`, default `02:00` business time; `Inventory:Reconciliation:Enabled`). A difference
is logged as an error and audited (`Reconcile`). R12 shows the same check on `/api/v1/inventory/reconciliation`.
