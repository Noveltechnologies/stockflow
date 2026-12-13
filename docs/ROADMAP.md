# StockFlow Roadmap & Progress

Source: master doc §20 (phases) and §29 (sprints). A phase is done only when its workflows and tests pass
(Definition of Done, §26), and it is committed to git.

| Phase | Deliverable | Status |
|---|---|---|
| 1 | Environment and solution setup (Sprint 1) | **Done** |
| 2 | Database and architecture foundation — ER diagram, column-level schema | Next |
| 3 | Authentication and authorization (ASP.NET Core Identity, roles, policies) | Backlog |
| 4 | Master data — categories, units, products, warehouses, suppliers, customers | Backlog |
| 5 | Inventory core — balances, ledger, adjustments, transfers | Backlog (needs business-rule answers) |
| 6 | Purchasing — POs, approval, goods receipts | Backlog (needs business-rule answers) |
| 7 | Sales — SOs, reservations, dispatches | Backlog (needs business-rule answers) |
| 8 | Dashboard and reports | Backlog |
| 9 | Testing and hardening (Playwright UI tests, rate limiting, concurrency tests) | Backlog |
| 10 | Deployment and documentation (Dockerfiles, Azure, user guide) | Backlog |

## Open business rules (must be confirmed before the related phase)

The master doc marks these as "pending business-rule confirmation".

| # | Question | Blocks |
|---|---|---|
| BR-1 | Purchase order approval: always required, above an amount threshold, or by role only? Can the creator approve their own PO? | Phase 6 |
| BR-2 | Stock reservations: enabled? Reserved on SO confirm, or manually? Do reservations expire? | Phase 7 |
| BR-3 | Negative stock: never allowed (assumed default), or allowed for specific roles? | Phase 5 |
| BR-4 | Costing / stock valuation: none for MVP, last purchase price, weighted average, or FIFO? (Dashboard "stock value" depends on it.) | Phases 5, 8 |
| BR-5 | Tax on PO/SO lines: none, single rate per line, or per-product tax class? | Phases 6, 7 |
| BR-6 | Adjustments: which reasons, and above what quantity/value does an adjustment need approval? | Phase 5 |
| BR-7 | Transfers: does dispatch from source need separate authorization from the creator? | Phase 5 |
| BR-8 | Warehouse-specific permissions (UserWarehouseAccess): in MVP or later? | Phase 3 |
| BR-9 | Over-receipt: may a goods receipt exceed the ordered quantity (with tolerance %)? | Phase 6 |

## Phase log

### A1 — Backbone (branch feature/A1-backbone)

- Single host (D1/C1): Web runs UI + /api/v1; Api is a class library; old API host and HTTP client removed.
- Domain model for all 30 tables with workflows, calculators; Identity (Guid keys) with RolePermission / UserWarehouseAccess.
- Migrations: IdentitySchema, DomainSchema, SeedReferenceData, DatabaseProtections, ReadCommittedSnapshot (InitialBaseline replaced).
- Cross-cutting services (audit, numbering, idempotency, clock, settings, scope, paging, allowedActions), error model, rate limiting, security headers.
- MudBlazor shell, sign-in, shared components; CI workflow, Dockerfile, ADRs 0001–0013, feature module guide.
- Business-rule questions BR-1..BR-9 above are answered by decisions D1–D12 (docs/adr).


### Phase 1 — Environment and solution setup (done)

- Installed .NET SDK 10.0.405; SQL Server 2022 via `docker-compose.yml` (port 14333, data volume).
- Solution `StockFlow.sln` with Domain / Application / Infrastructure / Api / Web + Unit/Integration test projects, references per Architecture.md.
- EF Core 10.0.16 (SQL Server), `StockFlowDbContext`, conventions (decimal 18,4; string 256), UTC audit interceptor.
- Initial migration `InitialBaseline` (empty schema baseline — domain tables wait for the Phase 2 ER review, per §13).
- Central exception handling + standard response envelope; `/health/live`, `/health/ready`; OpenAPI + Swagger UI (dev); `GET /api/v1/system/info`.
- Blazor dashboard shows live API + database status through a typed API client.
- Tests: 16 passing (unit: paging, envelope; integration: health, envelope, exception→status mapping).
- Acceptance (§29): builds ✔, starts locally ✔, DB connection ✔, initial migration ✔, health check ✔, git baseline ✔.
