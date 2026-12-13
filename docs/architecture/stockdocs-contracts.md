# Stock adjustment and transfer contracts (UI-first)

The adjustment (S-23..S-25) and transfer (S-26..S-28) screens call two application-service interfaces whose DTOs
are the API DTOs (UI-R1). Until the real services land, `StockFlow.Web/Mocks/StockDocs` implements them in memory.
The backend agent implements these interfaces **unchanged** (`StockAdjustmentService`, `StockTransferService`
in `src/StockFlow.Application/Adjustments/` and `.../Transfers/`; conventional registration picks them up and the
mock registration then steps aside automatically).

| File | Content |
|---|---|
| `src/StockFlow.Application/Adjustments/Contracts/IStockAdjustmentService.cs` | interface |
| `src/StockFlow.Application/Adjustments/Contracts/AdjustmentDtos.cs` | DTOs, filter, tabs, `AdjustmentActions` |
| `src/StockFlow.Application/Transfers/Contracts/IStockTransferService.cs` | interface |
| `src/StockFlow.Application/Transfers/Contracts/TransferDtos.cs` | DTOs, filter, tabs, `TransferActions` |

Common rules for every method: not signed in → `unauthenticated`; permission missing → `forbidden` (403);
document or warehouse outside the user's scope → `not_found` (404, never 403); stale `rowVersion` → `version_conflict`
(409); action not allowed in the current status → `invalid_transition` (422, via the domain workflow tables);
reasons are required, trimmed, ≤ 500 characters (`validation_failed`, field `reason`). Field paths in
`validation_failed` errors are camelCase: `warehouseId`, `reason`, `notes`, `lines`, `lines[i].productId`,
`lines[i].countedQuantity`, `lines[i].quantityChange`, `lines[i].unitCost`, `lines[i].quantityRequested`
(i = index in the request) and, for dispatch/receive, `lines[{stockTransferItemId}].quantityDispatched`,
`lines[{stockTransferItemId}].quantityReceived`, `lines[{stockTransferItemId}].varianceReason`. The pages show these
under the matching inputs. `insufficient_stock` carries `InsufficientStockLine` details with `LineId` = item id.

Sorting: `sort=field` / `sort=-field` where field is a list-DTO property name (camelCase, e.g. `adjustmentNumber`,
`createdAt`, `warehouseName`, `valueOfChange`, `transferNumber`, `sourceWarehouseName`); default `-createdAt`.
Search (`PageRequest.Search`) matches document number, notes and line SKUs.

Audit/history: pages show `HistoryTimeline` with `EntityType = "StockAdjustment"` / `"StockTransfer"` and the
document id; write audit rows with those entity types.

## IStockAdjustmentService (`/api/v1/stock-adjustments`)

| Method | Endpoint | Permission / rule | Errors |
|---|---|---|---|
| `ListAsync(AdjustmentFilter, PageRequest)` | GET | Inventory.View; rows in scope. Tabs: `All`, `AwaitingApproval` (Submitted, user has Adjustments.Approve, not creator/submitter), `MyDrafts` (Draft created by user) | — |
| `GetAsync(id)` | GET /{id} | Inventory.View + scope | not_found |
| `GetFormOptionsAsync()` | (form data; e.g. GET /stock-adjustments/form-options) | Adjustments.Create. Reasons in display order; Opening Stock only with Inventory.OpeningStock; threshold; currency | forbidden |
| `SearchProductsAsync(warehouseId, term, take)` | (e.g. GET /stock-adjustments/products?warehouseId=) | Adjustments.Create + scope; active products with on hand, available, average cost (null = none yet), HasTransactions | not_found |
| `PreviewAsync(AdjustmentSaveRequest)` | (e.g. POST /stock-adjustments/preview) | Adjustments.Create + scope; no side effects; skips incomplete lines; resulting change, value, unit-cost need, totals, `RequiresApproval`, `ApprovalHint` | forbidden, not_found |
| `CreateAsync(request)` | POST | Adjustments.Create (+ Inventory.OpeningStock for Opening Stock); number ADJ-YYYY-NNNNN | validation_failed, inactive_reference, forbidden, not_found |
| `UpdateAsync(id, request)` | PUT /{id} | Draft only; `request.RowVersion` | + version_conflict, invalid_transition |
| `DeleteAsync(id, rowVersion)` | DELETE /{id} | Draft never submitted, creator only (BR-GEN-03) | forbidden, invalid_transition, version_conflict |
| `SubmitAsync(id, rowVersion, key)` | POST /{id}/submit † | Adjustments.Create. Captures `OnHandAtSubmit`; BR-ADJ-03 → Posted (posting runs) or Submitted | insufficient_stock (when it posts), validation_failed, idempotency_mismatch, version_conflict, invalid_transition |
| `ApproveAsync(id, rowVersion, key)` | POST /{id}/approve † | Adjustments.Approve, not creator/submitter; posting re-checks stock (BR-ADJ-07) | self_approval, insufficient_stock, idempotency_mismatch, version_conflict, invalid_transition |
| `RejectAsync(id, reason, rowVersion)` | POST /{id}/reject | Adjustments.Approve, not creator/submitter → Draft | self_approval, validation_failed, version_conflict, invalid_transition |
| `CancelAsync(id, reason?, rowVersion)` | POST /{id}/cancel | Adjustments.Create; Draft/Submitted → Cancelled; reason optional in the contract (no column, audit only); the UI always asks for one | version_conflict, invalid_transition |
| `ReverseAsync(id, reason, rowVersion, key)` | POST /{id}/reverse † | Reversals.Post; Posted → Reversed, offsetting rows; the reversal must satisfy BR-INV-04 | insufficient_stock, validation_failed, idempotency_mismatch, version_conflict, invalid_transition |

† = Idempotency-Key (UUID). Same key + same body → the original response; different body/user/endpoint → `idempotency_mismatch`.

Computation rules the service owns (pages only display them, UI-R2):
- Line `ResultingChange` = `PostedQuantityChange` once posted; else Counted: counted − (`OnHandAtSubmit` ?? on hand now); Change: the entered change.
- Unit cost is required when the product has no average cost yet or the reason is Opening Stock (`UnitCostRequired`); value = change × (unit cost ?? average cost), rounded half away from zero to 2 decimals; `IncreaseValue`/`DecreaseValue`/`NetValue` are sums of rounded line values.
- `RequiresApproval`/`ApprovalReason` (detail) and `RequiresApproval`/`ApprovalHint` (preview) follow BR-ADJ-03/06. Texts used by the mock:
  "This adjustment needs approval because it decreases stock, so an Inventory Manager must approve it before it posts. Quantities are checked again at posting." /
  "This adjustment needs approval because its increase value (X) is above the approval threshold of T, so an Inventory Manager must approve it before it posts." /
  "No approval needed. Submitting posts this adjustment immediately." / "No approval needed. Opening stock posts as soon as it is submitted."
- `OnHandHasMoved` / line `OnHandMoved`: Submitted and current on hand ≠ `OnHandAtSubmit` (BR-ADJ-02).
- `RejectedByName`/`RejectedAt`: no column — read from the latest reject audit entry; only set while the document is a Draft.
- Opening Stock (BR-ADJ-06): increases only, unit cost required, product+warehouse without earlier transactions, Inventory.OpeningStock, never needs approval.

### allowedActions (adjustments)

`edit`, `delete`, `submit`, `approve`, `reject`, `cancel`, `reverse` (constants in `AdjustmentActions`, equal to
`DocumentActions`). Built with `AllowedActions.For(AdjustmentWorkflow.Instance, status, user, inScope)`:

| Action | Status | Permission | Extra rule |
|---|---|---|---|
| edit, submit | Draft | Adjustments.Create | Opening Stock also needs Inventory.OpeningStock |
| delete | Draft | Adjustments.Create | creator and never submitted |
| approve, reject | Submitted | Adjustments.Approve | not creator or submitter |
| cancel | Draft, Submitted | Adjustments.Create | — |
| reverse | Posted | Reversals.Post | — |

## IStockTransferService (`/api/v1/stock-transfers`)

Visibility: source **or** destination in scope (`InScopeAny`).

| Method | Endpoint | Permission / rule | Errors |
|---|---|---|---|
| `ListAsync(TransferFilter, PageRequest)` | GET | Inventory.View. Tabs: `All`; `AwaitingApproval` (Submitted, Transfers.Approve, not requester); `ToDispatch` (Approved, source in scope, Transfers.Dispatch); `InTransit` = "To receive" (In Transit, destination in scope, Transfers.Receive); `VarianceReview` | — |
| `GetAsync(id)` | GET /{id} | Inventory.View + visible | not_found |
| `GetDestinationWarehousesAsync()` | (form data) | Transfers.Create; every active warehouse (BR-TRF-01) | forbidden |
| `SearchProductsAsync(sourceId, term, take)` | (form data) | Transfers.Create + source in scope; on hand and available at source | not_found |
| `CreateAsync(request)` | POST | Transfers.Create; source in scope, destination active ≠ source; one line per product, qty > 0; TRF number | validation_failed, inactive_reference, not_found |
| `UpdateAsync(id, request)` | PUT /{id} | Draft; source in scope; RowVersion | + version_conflict, invalid_transition |
| `DeleteAsync(id, rowVersion)` | DELETE /{id} | Draft never submitted, creator | forbidden, invalid_transition, version_conflict |
| `SubmitAsync(id, rowVersion)` | POST /{id}/submit | Transfers.Create, source in scope | validation_failed, version_conflict, invalid_transition |
| `ApproveAsync(id, rowVersion)` | POST /{id}/approve | Transfers.Approve, not requester; no reservation | self_approval, version_conflict, invalid_transition |
| `RejectAsync(id, reason, rowVersion)` | POST /{id}/reject | Transfers.Approve, not requester → Draft | self_approval, validation_failed, version_conflict, invalid_transition |
| `DispatchAsync(id, TransferDispatchRequest, key)` | POST /{id}/dispatch † | Transfers.Dispatch + source in scope; 0 ≤ qty ≤ requested, ≤ available, at least one > 0, remainder dropped; Transfer Out at average cost (sets `UnitCost`) → In Transit | validation_failed, insufficient_stock, idempotency_mismatch, version_conflict, invalid_transition |
| `ReceiveAsync(id, TransferReceiveRequest, key)` | POST /{id}/receive † | Transfers.Receive + destination in scope; 0 ≤ qty ≤ dispatched; short line needs `VarianceReason`; Transfer In at dispatch cost → Received or Variance Review | validation_failed, idempotency_mismatch, version_conflict, invalid_transition |
| `AcknowledgeVarianceAsync(id, comment?, rowVersion)` | POST /{id}/acknowledge-variance | Transfers.Approve, not the receiver → Received; no stock change; comment to audit (UI asks for one) | self_approval, version_conflict, invalid_transition |
| `CancelAsync(id, reason, rowVersion)` | POST /{id}/cancel | Transfers.Create, source in scope; Draft/Submitted/Approved (BR-TRF-08) | validation_failed, version_conflict, invalid_transition |
| `GetTransferNotePdfAsync(id)` | GET /{id}/pdf | Inventory.View + visible; only when `print` is allowed | not_found, invalid_transition |

Line display fields: `QuantityDropped` = requested − dispatched once dispatched; `Variance` = dispatched − received
once received; `AvailableAtSource` filled before dispatch when the user can see the source. `HasVariance` = any
line short.

### allowedActions (transfers)

`edit`, `delete`, `submit`, `approve`, `reject`, `dispatch`, `receive`, `acknowledgeVariance`, `cancel`, `print`
(constants in `TransferActions`; `acknowledgeVariance` equals `DocumentActions.AcknowledgeVariance` — the endpoint
is `/acknowledge-variance`).

| Action | Status | Permission | Scope / rule |
|---|---|---|---|
| edit, submit | Draft | Transfers.Create | source in scope |
| delete | Draft | Transfers.Create | source in scope, creator, never submitted |
| approve, reject | Submitted | Transfers.Approve | not requester (creator or submitter) |
| dispatch | Approved | Transfers.Dispatch | source in scope |
| receive | In Transit | Transfers.Receive | destination in scope |
| acknowledgeVariance | Variance Review | Transfers.Approve | not the receiver |
| cancel | Draft, Submitted, Approved | Transfers.Create | source in scope |
| print | Approved, In Transit, Variance Review, Received | Inventory.View | visible (`AddExtra`) |

## Mocks

`StockDocsMockRegistration.AddStockDocsMocksIfMissing(services, configuration)` registers the mocks when
`StockFlow:UseMockServices` is true and no `IStockAdjustmentService` / `IStockTransferService` is registered yet
(call it after `AddApplication()`). Pages receive an `OperationProxy` exactly as for real services. Sample data:
12 adjustments and 12 transfers in every status (`MockStockDocsSampleData`), warehouses resolved by code from the
database, products from the screen designs with fake ids 9101–9110 (they are not in the product table; the real
service uses real products). The mock approval threshold is fixed at 1000 (the Settings default).

## Real implementation (M4-04..06, M5-01..05)

`StockAdjustmentService` / `StockTransferService` implement the interfaces unchanged, so the mocks no longer register
(also with `UseMockServices=true`). Form-data endpoints added: `GET /stock-adjustments/form-options`,
`GET /stock-adjustments/products?warehouseId=&search=&take=`, `POST /stock-adjustments/preview`,
`GET /stock-transfers/destinations`, `GET /stock-transfers/products?sourceWarehouseId=&search=&take=`. Action bodies:
`{ rowVersion, reason?, comment? }`; DELETE takes `rowVersion` in the body or as `?rowVersion=` (base64), returns 204.
Sort aliases `number`, `warehouse`, `source`, `destination` map to the DTO property names.
"No average cost yet" = `Product.AverageCost` = 0. A counted adjustment whose lines all match on hand at posting
posts no ledger rows (reversal then only changes the status). The transfer note is rendered by
`ITransferNoteRenderer` (Application/Transfers) → `Infrastructure/Documents/TransferNotePdf` (QuestPDF Community).
`OpeningStockImportService.CommitAsync` creates and posts one Opening Stock adjustment per warehouse in one transaction.
