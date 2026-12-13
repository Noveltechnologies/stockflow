# StockFlow architecture

Modular monolith, one deployable host (ADR 0001). Modules (Catalog, Inventory, Purchasing, Sales, Reports,
Administration) are folders/namespaces inside each layer.

## Layers

```
StockFlow.Web (host) ──▶ StockFlow.Api ──▶ StockFlow.Application ──▶ StockFlow.Domain
      │                                        ▲
      └──────────▶ StockFlow.Infrastructure ───┘
```

| Project | Contains | May reference |
|---|---|---|
| Domain | Entities for all 30 tables, enums (tinyint), workflow tables (`Workflows/`), behaviour methods throwing `invalid_transition`/`self_approval`, `TotalsCalculator`, `AverageCostCalculator` | nothing |
| Application | `IStockFlowDbContext`, Identity entity types, services (interface + `…Service`), DTOs, `Permissions`/`Roles`, `AppException`, envelopes, paging, scope, audit, numbering, idempotency, clock, settings, lookups | Domain, EF Core (not SqlServer), Identity stores |
| Infrastructure | `StockFlowDbContext` (IdentityDbContext, Guid keys), configurations, migrations, interceptor, Identity sign-in, current user, permission policies, SMTP, demo seeder, health check | Application |
| Api | Thin controllers under `api/v1/`, `[HasPermission]`, `[RequiresIdempotencyKey]`, model-state envelope | Application |
| Web | Blazor pages/layout/shared components, Program.cs pipeline, exception handler, rate limiting, security headers | all |

Architecture tests (`tests/StockFlow.UnitTests/Architecture`) enforce the references, "no DbContext in pages or
controllers", "Application services are registered", "no public Status setters" and "only
`Inventory/Posting` writes the ledger and balances".

## Request pipeline (Web)

Forwarded headers → correlation id (`X-Correlation-Id`) → request logging → exception handler (envelope for
`/api`, `/error` page otherwise) → HSTS + HTTPS redirect (non-Development) → security headers (CSP, nosniff,
frame-ancestors none, Referrer-Policy strict-origin) → status pages for non-API → authentication → rate limiter
(sign-in 10/min/IP, 300/min/user, 429 `rate_limited`) → authorization → antiforgery → static assets, Swagger
(Development), health, controllers, `/sign-out`, Razor components.

## Authentication and authorization

- ASP.NET Core Identity, Guid keys, tables in schema `identity` (`ApplicationUser`, `ApplicationRole`, `UserRole`, …).
- Cookie `StockFlow.Auth`: HttpOnly, Secure (non-Development), SameSite=Lax, 30 min sliding, 12 h absolute, security
  stamp checked every 5 min, inactive users rejected. Lockout 5 attempts / 15 min. Password ≥ 10 with upper, lower, digit.
- Sign-in page `/sign-in` is static SSR (SignInManager); one generic message for wrong email/password/inactive.
- Permissions: `identity.RolePermission` (matrix of 04-roles-permissions.md, seeded). Every permission name is a
  policy (`PermissionPolicyProvider`): `[HasPermission(...)]`, `[Authorize(Policy = ...)]`.
- Services re-check with `IAuthorizationGuard` (`Require` → 403, `RequireWarehouse` → 404).
- Warehouse scope: `identity.UserWarehouseAccess`; System Administrator, Inventory Manager, Viewer see all (ADR 0010).
- `/api` 401/403 always return the error envelope; pages redirect to `/sign-in?returnUrl=` or show access denied (S-47).

## Data

- 30 tables in schemas `identity`, `setup`, `catalog`, `inventory`, `purchasing`, `sales`, `audit`; singular names.
- Standard columns (`CreatedAt/By`, `ModifiedAt/By`) stamped by `AuditableEntityInterceptor`; `RowVersion` on
  editable entities (409 `version_conflict`); all `DateTime` stored as UTC `datetime2(3)`.
- Decimals: quantities/costs `decimal(18,4)`, amounts `decimal(18,2)`, percents `decimal(5,2)`.
- No cascade deletes except header → lines. Check constraints for every enum range and rule in 03-data-model.md.
- Ledger (`StockTransaction`, `StockPosting`) and `AuditLog` are insert-only: interceptor blocks updates/deletes, and
  the `stockflow_app` database role is denied UPDATE/DELETE on them. RCSI is on.
- Migrations (`Infrastructure/Persistence/Migrations`, history in `setup.__EFMigrationsHistory`):
  `IdentitySchema` → `DomainSchema` → `SeedReferenceData` (roles, permissions, CompanySetting) →
  `DatabaseProtections` (stockflow_app grants/denies) → `ReadCommittedSnapshot` (non-transactional).
- Retry-on-failure is enabled: explicit transactions use `db.ExecuteInTransactionAsync(...)`.

## Operation scopes (Blazor Server safety)

A Blazor circuit is one DI scope that lives as long as the browser tab, and several components load data at
the same time. To stop them sharing one DbContext, every conventional Application service resolved outside an
operation is an `OperationProxy`: each call creates a child scope (`OperationScopeMarker.IsActive = true`),
copies the caller's principal (`IPrincipalAccessor`), runs the real implementation and disposes the scope when
the returned task completes. Inside the child scope all services are real and share one DbContext and
transaction. `[CallerScope]` services (`UserAccessService`, which backs `ICurrentUser`) are not proxied; it loads
through a private scope into a process-wide 5-minute cache (`Invalidate(userId)` on changes).

## Cross-cutting services (Application)

| Service | Purpose |
|---|---|
| `ICurrentUser` | Id, name, roles, permissions, warehouses, `HasAllWarehouses` (cached per request) |
| `IAuthorizationGuard` | Permission (403) and warehouse scope (404) checks |
| `IAuditWriter` / `IAuditQueryService` | Audit rows in the caller's transaction; entity history |
| `IDocumentNumberService` | `PREFIX-YYYY-NNNNN` per type and business year |
| `IIdempotencyService` | Idempotency-Key replay / mismatch (7-day retention) |
| `IBusinessClock` | UTC now, business time zone, business date |
| `ISettingsService` | Company settings (read) |
| `IProductLookupService`, `IPartnerLookupService`, `IWarehouseLookupService` | Pickers |
| `INavBadgeService`, `ISearchService`, `IProfileService`, `ISignInService` | Shell |

## Error model

`AppException`/`DomainException` codes: validation_failed 400, unauthenticated 401, forbidden 403, not_found 404,
version_conflict 409, already_posted 409, insufficient_stock / invalid_transition / self_approval /
inactive_reference / over_receipt / idempotency_mismatch 422, rate_limited 429, server_error 500, unavailable 503.
Body: `{success:false, message, errors:[{code, field, detail}], traceId}`. Success: `{success:true, message, data}`;
lists: `data = {items, page, pageSize, totalCount}`. The UI maps codes to the spec texts with `ErrorMessages`.

## UI

MudBlazor 9.15.0 (ADR 0013) themed from the spec tokens. Shell: 56 px top bar (logo, company name, global search,
user menu), left nav 240 → 64 px with permission-filtered groups and approver badges, breadcrumbs, 24 px content
padding, "Reconnecting…" banner. Shared components are listed in the feature module guide.
