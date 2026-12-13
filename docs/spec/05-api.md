# API specification (spec v1.1)

REST API at `/api/v1`. The API and the Blazor screens call the same application handlers, so validation, authorization and business rules are identical either way.

## Conventions
- **Authentication:** the same cookie session as the web app. Token access out of MVP.
- **Format:** JSON camelCase. Timestamps ISO 8601 UTC (`2026-12-11T09:30:00.000Z`); business dates `YYYY-MM-DD`.
- **Success envelope:** `{ "success": true, "message": "...", "data": { ... } }`. Lists: `data: { items, page, pageSize, totalCount }`.
- **Error envelope:** `{ "success": false, "message": "...", "errors": [ { "code", "field", "detail" } ], "traceId": "..." }`. No stack traces or SQL.
- **Paging/sorting:** `page` (from 1), `pageSize` (default 25, max 100), `sort=field` or `sort=-field`, `search=text`, filters as query params.
- **Concurrency:** updates and actions send `rowVersion`; mismatch → 409 `version_conflict`.
- **Idempotency:** every action that posts stock requires `Idempotency-Key` header (UUID). Same key + same body → original response; same key + different body → 422 `idempotency_mismatch`.
- **Actions** are `POST` sub-resources (`/purchase-orders/{id}/approve`); no endpoint sets a status directly.
- **Rate limits:** 10 sign-in attempts/min per IP; 300 requests/min per user; 429.
- **Every document response carries `allowedActions`** (U1): action names the current user may take now, from status, permission and scope.

| Status | When | Codes |
|---|---|---|
| 200/201/204 | Success; 201 with Location on create | — |
| 400 | Malformed / field validation | validation_failed |
| 401 | Not signed in | unauthenticated |
| 403 | Lacks permission | forbidden |
| 404 | Missing or out of scope | not_found |
| 409 | Stale row version or already posted | version_conflict, already_posted |
| 422 | Business rule broken | insufficient_stock, invalid_transition, self_approval, inactive_reference, over_receipt, idempotency_mismatch |
| 429 | Rate limit | rate_limited |
| 500/503 | Unexpected / retries exhausted | server_error, unavailable |

## Endpoint catalogue (relative to /api/v1; † needs Idempotency-Key; CRUD = GET list, GET {id}, POST, PUT {id}, DELETE {id} for drafts only)
| Resource | Endpoints | Permission |
|---|---|---|
| Auth | POST /auth/sign-in, /auth/sign-out, /auth/forgot-password, /auth/reset-password, /auth/change-password, /auth/mfa/setup, /auth/mfa/verify; GET /auth/me (profile, permissions, warehouses) | Anonymous for sign-in and reset; signed in for rest |
| Users | GET /users, GET /users/{id}, POST /users, PUT /users/{id}, POST /users/{id}/activate, /deactivate, /send-password-reset; PUT /users/{id}/roles, PUT /users/{id}/warehouses | Users.Manage |
| Roles | GET /roles, GET /roles/{id}, PUT /roles/{id}/permissions, GET /permissions | Roles.Manage |
| Settings | GET /settings, PUT /settings | Settings.Manage (GET: signed in) |
| Categories, units | CRUD on /categories and /units-of-measure (no DELETE); POST /{id}/activate, /deactivate | Products.Manage; GET MasterData.View |
| Products | CRUD on /products (no DELETE); /activate, /deactivate; GET /products/{id}/stock | Products.Manage; GET MasterData.View |
| Warehouses | CRUD on /warehouses (no DELETE); /activate, /deactivate | Warehouses.Manage; GET MasterData.View |
| Suppliers | CRUD (no DELETE); /activate, /deactivate; GET /suppliers/{id}/purchase-orders | Suppliers.Manage; GET MasterData.View |
| Customers | CRUD (no DELETE); /activate, /deactivate; GET /customers/{id}/sales-orders | Customers.Manage; GET MasterData.View |
| Imports | GET /imports/templates/{entity}; POST /imports/{entity}/dry-run (multipart CSV); POST /imports/{entity}/commit | Import.Run (opening stock: Inventory.OpeningStock) |
| Inventory | GET /inventory/balances, GET /inventory/balances/{productId}/{warehouseId}, GET /inventory/low-stock, GET /inventory/in-transit, GET /inventory/reconciliation | Inventory.View (reconciliation: Inventory.OpeningStock) |
| Ledger | GET /stock-transactions, GET /stock-transactions/{id} | Inventory.View |
| Adjustments | CRUD on /stock-adjustments; POST /{id}/submit†, /approve†, /reject, /cancel, /reverse† | Adjustments.Create/.Approve; Reversals.Post |
| Transfers | CRUD on /stock-transfers; POST /{id}/submit, /approve, /reject, /dispatch†, /receive†, /acknowledge-variance, /cancel; GET /{id}/pdf | Transfers.* |
| Purchase orders | CRUD on /purchase-orders; POST /{id}/submit, /approve, /reject, /cancel, /close; GET /{id}/pdf | PurchaseOrders.* |
| Goods receipts | CRUD on /goods-receipts (create needs purchaseOrderId); POST /{id}/post†, /reverse†; GET /{id}/pdf | GoodsReceipts.Post; Reversals.Post |
| Sales orders | CRUD on /sales-orders; POST /{id}/confirm, /cancel, /close | SalesOrders.* |
| Sales dispatches | CRUD on /sales-dispatches (create needs salesOrderId); POST /{id}/post†, /reverse†; GET /{id}/pdf (delivery note) | SalesDispatches.Post; Reversals.Post |
| Dashboard | GET /dashboard?warehouseId= (U3) | Dashboard.View |
| Search | GET /search?q= → up to 8 documents, products, partners (U2) | Inventory.View or MasterData.View; scoped |
| Reports | GET /reports/{code}?format=json|csv|xlsx (R01–R12) | Reports.View / .Export |
| Audit | GET /audit-logs, GET /audit-logs/{id} | AuditLog.View |
| Health | GET /health/live, GET /health/ready (outside /api/v1, anonymous, no details) | — |

Example:
```
POST /api/v1/goods-receipts/418/post
Idempotency-Key: 6f1c2b7e-3f5a-4c1e-9b2a-8d0e4f7a1c33
{ "rowVersion": "AAAAAAAAB9E=" }
→ { "success": true, "message": "Goods receipt GRN-2026-00418 posted",
    "data": { "goodsReceiptId": 418, "status": "Posted", "purchaseOrderStatus": "PartiallyReceived", "stockPostingId": 90211 } }
```
