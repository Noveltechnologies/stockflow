# Milestone note: MVP build (December 2026)

## What was built

StockFlow is a single-company, multi-warehouse inventory system: one ASP.NET Core host (.NET 10) serving the
Blazor Server UI (MudBlazor 9) and the REST API `/api/v1`, on SQL Server 2022 through EF Core 10.

- **Backbone (M1–M2):** clean layering with architecture tests, operation-scoped services (each UI or API call gets
  its own DbContext), Identity with permission policies and warehouse scope, MFA for administrators, audit log,
  idempotency keys, rate limiting, security headers, health checks, CI.
- **Master data (M3):** categories, units, products, warehouses, suppliers, customers; exports; CSV import.
- **Posting engine (M4):** the only writer of the ledger (`StockTransaction`) and balances; moving average cost;
  reservations; adjustments and opening stock; nightly ledger reconciliation (R12).
- **Documents (M5–M7):** transfers with in-transit and variance review; purchase orders, goods receipts and
  reversals; sales orders with reservations, dispatches and reversals; four PDFs (PO, GRN, delivery note,
  transfer note) on one shared QuestPDF layout.
- **Insight (M8):** dashboard, reports R01–R12 with CSV/Excel export, global search, low-stock digest.

## Final integration pass (`feature/D-final`)

- Development demo data seeder that drives the real services as the demo users (40 products, 10 suppliers,
  15 customers, opening stock, 20 POs, 20 SOs, 10 transfers, 10 adjustments + 3 opening-stock adjustments, every
  status, reversed receipt and dispatch).
- In-memory UI mocks, sample-data badge and mock tests removed.
- Reconciliation worker registered with `AddHostedService` (was an assembly HostingStartup).
- Transfer note moved to the shared PDF renderer.
- Company logo in the shell and sign-in pages; Enter in global search opens the first result.
- Dashboard tiles link to the lists' own tabs; R12 is a real report.
- Bugs found by the browser click-through and fixed: the purchase order, goods receipt, sales order, dispatch,
  audit log and user lists always showed no rows (grid `Search` passed as literal text); posting a receipt,
  dispatch, PO or SO asked "Discard changes?" after saving.

## Tests

| Suite | Tests |
|---|---|
| Unit + architecture (`tests/StockFlow.UnitTests`) | 322 passed |
| Integration on SQL Server (`tests/StockFlow.IntegrationTests`) | 460 passed |

Build: 0 warnings, 0 errors. `dotnet ef migrations has-pending-model-changes`: none.

## Known gaps

- No Playwright end-to-end suite, load test, OWASP ZAP baseline, backup-restore rehearsal, accessibility audit or UAT.
- Not deployed to Azure; no production secrets, backups or alerts.
- QuestPDF Community licence: check the revenue threshold before production use.
- Demo postings all carry the seeding time.
