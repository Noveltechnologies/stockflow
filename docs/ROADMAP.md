# StockFlow status

The original 10-phase plan and its open business-rule questions are closed: the rules were settled in
[docs/requirements](requirements) and the ADRs ([docs/adr](adr)). This page tracks the MVP backlog milestones
(`docs/requirements/mvp-backlog.xlsx`, sheet "Milestones"). Detail: [progress/mvp-build.md](progress/mvp-build.md).

Status as of 14 Dec 2026: **MVP feature-complete (M1–M8); hardening (M9) and production (M10) partly done.**

| Milestone | Built | Not done / notes |
|---|---|---|
| M1 Foundation and CI | Solution layout (Domain / Application / Infrastructure / Api / Web), one-host Blazor Server + `/api/v1`, SQL Server in Docker, EF Core migrations, CI (build with `-warnaserror`, model-vs-migration check, unit + integration tests on SQL Server), Dockerfile, health checks | — |
| M2 Identity, audit, settings | ASP.NET Core Identity, 6 roles, permission policies, warehouse scope, password policy, lockout, reset links, MFA (required for System Administrators, SEC-03), session timeouts, audit log with before/after, company settings, logo upload, user and role admin | — |
| M3 Master data | Categories (2 levels), units, products, warehouses, suppliers, customers with deactivation checks, CSV/Excel export, CSV import with dry run | — |
| M4 Posting engine | Single posting service for ledger and balances, moving average cost, reservations, negative-stock guard, idempotency keys, adjustments with approval threshold, opening stock (form and import), nightly R12 reconciliation job | — |
| M5 Transfers (Gate 2) | Draft → Submitted → Approved → In Transit → (Variance Review) → Received, in-transit view, transfer note PDF | Gate 2 sign-off is a business step |
| M6 Purchasing | Purchase orders with threshold approval, goods receipts (partial, tolerance, reversal), short-close, PO and GRN PDFs | — |
| M7 Sales | Sales orders with reservation on confirm, dispatches (partial, reversal), short-close, delivery note PDF | — |
| M8 Dashboard and reports | Role-aware dashboard, R01–R12 with CSV/Excel export, global search, low-stock digest email | — |
| M9 Hardening and UAT (Gate 3) | Rate limiting, security headers, optimistic concurrency, randomized posting tests, page smoke tests, Development demo data seeder, manual browser click-through of every role | Playwright end-to-end suite not written; load test not run; **OWASP ZAP baseline not run**; backup-restore rehearsal, accessibility audit and UAT not performed |
| M10 Production and docs | README with a one-command quick start, `docker compose up` demo stack (app + database + demo data, checked in CI from a fresh copy), user guide, architecture and contract docs, all requirements documents in [requirements](requirements), Docker image, MIT licence, Gitleaks secret scan in CI, branch protection, issue templates, release v1.0.0 ([CHANGELOG](../CHANGELOG.md)) | **Azure deployment not performed** (no environment, secrets, backups or alerts provisioned); migration runbook and initial data load from company spreadsheets not done; the final demonstration runs from a fresh copy with demo data (`docker compose up`) |

## Known limitations

- **QuestPDF** runs under the Community licence, which is free only below QuestPDF's revenue threshold
  (USD 1M annual gross revenue at the time of writing). A larger company needs a commercial licence.
- Demo documents are created at seeding time (order dates are back-dated up to 40 days, but postings carry the
  seeding time), so the movement ledger shows one busy day.
