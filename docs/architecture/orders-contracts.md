# Purchasing and sales service contracts (UI-R1)

The purchasing and sales screens (S-29 to S-38) call four application-service interfaces. Their DTOs are the
`/api/v1` DTOs field for field, so the API controllers and the Blazor pages share one contract. The real implementations
(`PurchaseOrderService`, `GoodsReceiptService` in `Application/Purchasing`; `SalesOrderService`,
`SalesDispatchService` in `Application/Sales`) are registered by convention, so the in-memory mocks in
`src/StockFlow.Web/Mocks/` no longer load (see the last section).

| Interface | File | API base |
|---|---|---|
| `IPurchaseOrderService` | `src/StockFlow.Application/Purchasing/Contracts/IPurchaseOrderService.cs` | `/api/v1/purchase-orders` |
| `IGoodsReceiptService` | `src/StockFlow.Application/Purchasing/Contracts/IGoodsReceiptService.cs` | `/api/v1/goods-receipts` |
| `ISalesOrderService` | `src/StockFlow.Application/Sales/Contracts/ISalesOrderService.cs` | `/api/v1/sales-orders` |
| `ISalesDispatchService` | `src/StockFlow.Application/Sales/Contracts/ISalesDispatchService.cs` | `/api/v1/sales-dispatches` |

DTOs: `PurchaseOrderDtos.cs`, `GoodsReceiptDtos.cs` (Purchasing/Contracts) and `SalesOrderDtos.cs` and
`SalesDispatchDtos.cs` (Sales/Contracts). The XML comments on each member give units, rounding and who may see it.

## Rules for every implementation

- **Naming.** The implementation class name ends in `Service`, so `AddConventionalServices` registers it. Once a
  real implementation is registered, the mock for that interface turns itself off automatically.
- **Permission and scope.** Check the permission named for each method with `IAuthorizationGuard`. A document in a
  warehouse outside the user's scope is reported as `not_found`, never `forbidden` (BR-SEC-02). List methods only
  return rows from the user's warehouses (`InScope`).
- **Concurrency.** Every state change takes the `RowVersion` from the last read. If it is stale, throw
  `version_conflict`.
- **Return value.** Every state change returns the fresh document DTO, with new `AllowedActions` and `RowVersion`.
  The pages render that DTO straight away and do not reload.
- **Idempotency.** `PostAsync` and `ReverseAsync` take an `idempotencyKey` (ConfirmDialog's `ctx.IdempotencyKey`).
  - Same key and same document: return the stored result instead of posting twice.
  - Same key, different document: throw `idempotency_mismatch`.
- **Field errors.** Validation errors are `AppException` with `Errors` keyed by camelCase field path:
  - PO and SO save requests: `lines[i].field`, where `i` is the line's position in the request.
  - Goods receipt and dispatch save requests: `lines[{purchaseOrderLineId}].quantity` and
    `lines[{salesOrderLineId}].quantity`, keyed by the order-line id. The pages rely on these keys.
- **allowedActions.** `AllowedActions` uses the vocabulary below. Build it with
  `AllowedActions.For(workflow, status, user, inScope)` plus `.Add`/`.AddExtra`. The pages render only these
  buttons and never apply permission rules themselves (UI-R2).

## Contract extensions (C-orders)

- `PurchaseOrderLineRequest.TaxRatePercent` and `SalesOrderLineRequest.TaxRatePercent` are `decimal?`: null means
  `Settings.DefaultTaxRatePercent` (BR-PUR-02). The pages still send the value they show.
- Action sub-resources take `DocumentActionRequest { rowVersion, reason }` (Purchasing/Contracts). DELETE takes the
  row version as `?rowVersion=<base64>` or the same JSON body.
- Templates: `GET /purchase-orders/{id}/receipts/new` and `GET /sales-orders/{id}/dispatches/new`.
- `over_receipt` with several lines over: one error per line (`lines[{poLineId}].quantity`), `Details` = first line.
- PDFs: `GET /purchase-orders/{id}/pdf`, `/goods-receipts/{id}/pdf`, `/sales-dispatches/{id}/pdf` (delivery note,
  no prices) built with `IPdfDocumentRenderer` (ADR-0014).

## allowedActions vocabulary

These are the `DocumentActions` constants (`StockFlow.Domain.Workflows`). `print` is
`OrderDocumentActions.Print`, defined in `IPurchaseOrderService.cs`.

| Document | Names |
|---|---|
| Purchase order | `edit`, `delete`, `submit`, `approve`, `reject`, `cancel`, `close`, `createReceipt`, `print` |
| Goods receipt | `edit`, `delete`, `post`, `reverse`, `print` |
| Sales order | `edit`, `delete`, `confirm`, `cancel`, `close`, `createDispatch` |
| Sales dispatch | `edit`, `delete`, `post`, `reverse`, `print` |

When each name is offered (the mock follows this exactly):

- **PO** (warehouse in scope):
  - `edit` and `submit`: Draft, user has Create.
  - `delete`: Draft that was never submitted, created by this user.
  - `approve` and `reject`: Submitted, user has Approve, and the user is neither the creator nor the submitter
    (BR-PUR-05).
  - `cancel`: Draft, Submitted or Approved with no receipts, user has Create.
  - `close`: Partially Received, user has Approve.
  - `createReceipt`: Approved or Partially Received, user has GoodsReceipts.Post.
  - `print`: any status except Draft.
- **Goods receipt**:
  - `edit`, `delete` and `post`: Draft, user has GoodsReceipts.Post.
  - `reverse`: Posted, user has Reversals.Post, and the PO is not Closed or Cancelled.
  - `print`: Posted or Reversed.
- **SO**:
  - `edit`: Draft, user has Create.
  - `delete`: Draft created by this user.
  - `confirm`: Draft, user has Confirm.
  - `cancel`: Draft or Confirmed with no dispatches, user has Confirm.
  - `close`: Partially Dispatched, user has Confirm.
  - `createDispatch`: Confirmed or Partially Dispatched with reserved quantity above 0, user has SalesDispatches.Post.
- **Dispatch**: the same rules as a goods receipt. For `reverse`, the SO must not be Closed or Cancelled.

## Methods and the errors they may throw

Every method can also throw `not_found` (wrong id, or a warehouse out of scope) and `forbidden` (missing permission).
Every write can also throw `version_conflict`. Those three are not repeated in the lists below.

### IPurchaseOrderService (PurchaseOrders.View to read)

| Method | Permission | Errors besides the common ones |
|---|---|---|
| `ListAsync(PurchaseOrderFilter, PageRequest, ct)` → `PagedResult<PurchaseOrderListItemDto>` | View | — |
| `GetAsync(id, ct)` → `PurchaseOrderDto` | View | — |
| `CreateAsync(PurchaseOrderSaveRequest, ct)` → `PurchaseOrderDto` | Create | `validation_failed`, `inactive_reference` (supplier, product) |
| `UpdateAsync(id, PurchaseOrderSaveRequest, ct)` → `PurchaseOrderDto` | Create | as Create, plus `invalid_transition` (not Draft) |
| `DeleteAsync(id, rowVersion, ct)` | Create | `invalid_transition` (submitted before, or not the creator) |
| `SubmitAsync(id, rowVersion, ct)` → `PurchaseOrderDto` | Create | `invalid_transition`, `validation_failed` (no lines), `inactive_reference` |
| `ApproveAsync(id, rowVersion, ct)` → `PurchaseOrderDto` | Approve | `invalid_transition`, `self_approval` |
| `RejectAsync(id, reason, rowVersion, ct)` → `PurchaseOrderDto` | Approve | `invalid_transition`, `self_approval`, `validation_failed` (reason) |
| `CancelAsync(id, reason, rowVersion, ct)` → `PurchaseOrderDto` | Create | `invalid_transition` (has receipts, or wrong status), `validation_failed` (reason) |
| `CloseAsync(id, reason, rowVersion, ct)` → `PurchaseOrderDto` | Approve | `invalid_transition` (not Partially Received), `validation_failed` (reason) |
| `GetPdfAsync(id, ct)` → `byte[]` | View | — (`print` is offered only after Draft) |

Notes:
- `PurchaseOrderFilter.Tab` takes the `PurchaseOrderTabs` values `all`, `drafts`, `awaiting-approval`,
  `open-for-receipt` and `closed`. `PurchaseOrderTabs.StatusesFor(tab)` maps a tab to its statuses: `closed` means
  Closed and Cancelled.
- `SubmitAsync` sets `IsAutoApproved` and Approved when `GrandTotal ≤ ApprovalThreshold` (the Settings value at
  submit time).
- `RejectAsync` returns the order to Draft and fills `RejectedReason`, `RejectedAt` and `RejectedByName`. The form
  shows them as a banner.
- `PurchaseOrderLineDto.MaxReceivableQuantity` is `ordered × (1 + tolerance/100) − received`, rounded to the unit's
  decimals.

### IGoodsReceiptService (PurchaseOrders.View to read)

| Method | Permission | Errors besides the common ones |
|---|---|---|
| `ListAsync(GoodsReceiptFilter, PageRequest, ct)` | View | — |
| `GetAsync(id, ct)` → `GoodsReceiptDto` | View | — |
| `GetNewAsync(purchaseOrderId, ct)` → `GoodsReceiptDto` (template, `GoodsReceiptId = 0`, nothing saved) | GoodsReceipts.Post | `invalid_transition` (PO not Approved or Partially Received) |
| `CreateAsync(GoodsReceiptSaveRequest, ct)` | GoodsReceipts.Post | `validation_failed`, `over_receipt` (per line, field `lines[{poLineId}].quantity`, `OverReceiptDetails`), `invalid_transition` |
| `UpdateAsync(id, GoodsReceiptSaveRequest, ct)` | GoodsReceipts.Post | as Create, plus `already_posted` |
| `DeleteAsync(id, rowVersion, ct)` | GoodsReceipts.Post | `already_posted` |
| `PostAsync(id, rowVersion, idempotencyKey, ct)` | GoodsReceipts.Post | `already_posted`, `over_receipt` (checked again against the current PO), `invalid_transition` (PO closed), `idempotency_mismatch` |
| `ReverseAsync(id, reason, rowVersion, idempotencyKey, ct)` | Reversals.Post | `invalid_transition` (not Posted, or PO Closed), `insufficient_stock` (`InsufficientStockLine` list; the stock was already used), `validation_failed` (reason), `idempotency_mismatch` |
| `GetPdfAsync(id, ct)` | View | — (`print` is offered only after Draft) |

What posting and reversing do:
- **Post**: adds stock (a `GoodsReceipt` ledger posting) at the PO line's unit price, increases the PO lines'
  received quantity and recalculates the PO status.
- **Reverse**: does the opposite and reopens the PO lines.

### ISalesOrderService (SalesOrders.View to read)

| Method | Permission | Errors besides the common ones |
|---|---|---|
| `ListAsync(SalesOrderFilter, PageRequest, ct)` | View | — |
| `GetAsync(id, ct)` → `SalesOrderDto` | View | — |
| `CreateAsync(SalesOrderSaveRequest, ct)` | Create | `validation_failed`, `inactive_reference` (customer, product) |
| `UpdateAsync(id, SalesOrderSaveRequest, ct)` | Create | as Create, plus `invalid_transition` |
| `DeleteAsync(id, rowVersion, ct)` | Create | `invalid_transition` (not Draft, or not the creator) |
| `ConfirmAsync(id, rowVersion, ct)` | Confirm | `insufficient_stock` (`Details` = `IReadOnlyList<InsufficientStockLine>` with `LineId` = `SalesOrderLineId`; nothing reserved), `invalid_transition`, `inactive_reference` |
| `CancelAsync(id, reason, rowVersion, ct)` | Confirm | `invalid_transition` (has dispatches), `validation_failed` (reason) |
| `CloseAsync(id, reason, rowVersion, ct)` | Confirm | `invalid_transition` (not Partially Dispatched), `validation_failed` (reason) |

Notes:
- **Filter tabs.** `SalesOrderTabs` values are `all`, `drafts`, `awaiting-dispatch` and `closed`.
  `awaiting-dispatch` means Confirmed or Partially Dispatched. `closed` means Closed or Cancelled.
- **Shipping address.** If the save request has no `ShippingAddress`, the service copies it from the customer.
- **Available.** `SalesOrderLineDto.Available` is filled only for a Draft and only for users with Inventory.View;
  otherwise it is null. It is a display hint. The all-or-none check at confirm decides (BR-30).
- **Releasing stock.** Cancel and close release the outstanding reservations.

### ISalesDispatchService (SalesOrders.View to read)

| Method | Permission | Errors besides the common ones |
|---|---|---|
| `ListAsync(SalesDispatchFilter, PageRequest, ct)` | View | — |
| `GetAsync(id, ct)` → `SalesDispatchDto` | View | — |
| `GetNewAsync(salesOrderId, ct)` → template (`SalesDispatchId = 0`) | SalesDispatches.Post | `invalid_transition` (SO not Confirmed or Partially Dispatched) |
| `CreateAsync(SalesDispatchSaveRequest, ct)` | SalesDispatches.Post | `validation_failed` (`lines[{soLineId}].quantity` ≤ reserved remaining), `invalid_transition` |
| `UpdateAsync(id, SalesDispatchSaveRequest, ct)` | SalesDispatches.Post | as Create, plus `already_posted` |
| `DeleteAsync(id, rowVersion, ct)` | SalesDispatches.Post | `already_posted` |
| `PostAsync(id, rowVersion, idempotencyKey, ct)` | SalesDispatches.Post | `already_posted`, `insufficient_stock`, `validation_failed` (above reserved remaining), `idempotency_mismatch` |
| `ReverseAsync(id, reason, rowVersion, idempotencyKey, ct)` | Reversals.Post | `invalid_transition` (not Posted, or SO Closed), `validation_failed` (reason), `idempotency_mismatch` |
| `GetPdfAsync(id, ct)` | View | — (`print` is offered only after Draft) |

Notes:
- `SalesDispatchLineDto.UnitCost` is the average cost at posting. It is null unless the dispatch is posted and the
  user has Reversals.Post or Settings.Manage (Inventory Manager or admin).
- **Post**: reduces on hand and reserved, then recalculates the SO status.
- **Reverse**: restores both and reopens the SO for dispatch.

## Mocks (sample data)

**Status:** all four interfaces have real implementations, so `AddOrderMocksIfMissing` registers none of the order
mocks and none of the sample-catalogue lookup decorators (they are only added when at least one order mock is
added), even with `UseMockServices = true`. The "Sample data" badge disappears. The mock classes stay for the unit
tests in `tests/StockFlow.UnitTests/Mocks/`. The description below is historical.

- **Location.** `src/StockFlow.Web/Mocks/` holds an `OrdersMockStore` singleton, a seed and one
  `Mock*Service` per interface.
- **Seed contents.**
  - 20 POs (PO-2026-00112 to 00131) and 20 SOs (SO-2026-00225 to 00244) covering every status.
  - Goods receipts and dispatches covering posted, draft and reversed.
  - The documents shown in the mockups: PO-2026-00131, PO-2026-00127 and SO-2026-00244.
- **When the mocks are registered.** `AddMockServicesIfMissing(services, configuration)` is called once from
  Program.cs. It registers a mock only when `StockFlow:UseMockServices` is true (true in
  `appsettings.Development.json` and in the integration-test fixture) **and** no implementation of that interface
  is registered yet.
- **Lookups.** In mock mode the product and partner lookups fall back to the sample catalogue (SKU-1001, Northline
  Fasteners, Harbour Logistics, …), but only when the database has no matching data.
- **Users.** The mocks know the demo users by email. This is how the no-self-approval and creator-only-delete rules
  work.
- **Badge.** The shell shows a "Sample data" badge while any mock is active.
- **Tests.** Unit tests in `tests/StockFlow.UnitTests/Mocks/` pin the transitions. A real implementation should pass
  the same scenarios.
