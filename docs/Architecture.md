# StockFlow Architecture

## Style

Modular monolith (master doc §7). One deployable API + one Blazor front end, with logical modules
(Products, Warehouses, Inventory, Purchasing, Sales, Reporting) separated by folder/namespace inside each layer.

## Layers and dependencies

```
StockFlow.Web ──HTTP──▶ StockFlow.Api ──▶ StockFlow.Application ──▶ StockFlow.Domain
                              │                    ▲
                              └──▶ StockFlow.Infrastructure ──┘
```

- **Domain** – entities, enums, invariants, status transitions. No framework dependencies.
- **Application** – use cases, DTOs, `ApiResponse<T>`, `NotFoundException` / `ValidationException` / `ConflictException`, `ICurrentUser`.
- **Infrastructure** – `StockFlowDbContext`, EF configurations (`Persistence/Configurations`), migrations (`Persistence/Migrations`), audit interceptor, health check registration.
- **Api** – controllers under `/api/v1`, `GlobalExceptionHandler`, OpenAPI, health endpoints.
- **Web** – Blazor (Interactive Server). Calls the API through the typed `StockFlowApiClient`; never references Infrastructure or the database.

## Cross-cutting decisions (Sprint 1)

| Concern | Decision |
|---|---|
| Response format | Every endpoint returns `{ success, message, data, errors }`. Model-validation failures use the same envelope. |
| Error mapping | `ValidationException`→400, `NotFoundException`→404, `ConflictException`/`DbUpdateConcurrencyException`→409, `DomainException`→422, anything else→500 with trace id only (no internals leaked). |
| Timestamps | UTC only. `AuditableEntity` Created/Modified fields are stamped by `AuditableEntityInterceptor`, not by callers. |
| Decimals | Convention `decimal(18,4)` for quantities and money unless a column overrides it. |
| Strings | Convention max length 256 unless a column overrides it. |
| Health | `/health/live` (no dependencies) and `/health/ready` (EF DbContext check). |
| Resilience | SQL Server retry-on-failure is enabled. **Consequence:** any explicit transaction (all stock posting) must run inside `db.Database.CreateExecutionStrategy().ExecuteAsync(...)`. |
| Secrets | user-secrets in development, environment variables in deployed environments. Nothing in git. |

## Inventory integrity rules (to be enforced from Phase 5)

From master doc §10 and §18 — recorded here so every later module is designed against them:

1. Balances change only together with a `StockTransaction` row, in the same DB transaction.
2. `StockTransaction` is an immutable ledger; corrections are compensating transactions.
3. `InventoryBalance` has a `RowVersion` concurrency token and a unique (ProductId, WarehouseId) index.
4. Posting operations (receipt, dispatch, transfer, adjustment) are idempotent: a unique key on the source document prevents double posting.
5. Product and warehouse must be Active at posting time.
6. All authorization is enforced on the server.
