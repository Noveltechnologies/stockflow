# Changelog

## v1.0.1 — 14 Dec 2026

### Added

- `.env.example` documents every setting the app reads, in 7 groups: ports, database, startup and demo
  data, email (SMTP), background jobs, security, logging. Each setting has its default and an explanation.
  The file is optional: `docker compose up` still works without a `.env`.
- docker compose passes every setting to the app (before, only the ports and the SQL password were used).
- Unit tests keep `.env.example` and `docker-compose.yml` in step.

### Fixed

- In the Docker container the app could not write to `App_Data`, so uploading a company logo failed, and so
  did saving emails (such as password-reset links) when no SMTP server is set. The folder is now writable
  by the app user and kept in its own volume.

## v1.0.0 — 14 Dec 2026

First release: the StockFlow MVP as defined by the requirements specification v1.1
([docs/requirements](docs/requirements)). Milestones M1–M8 are complete; M9 and M10 are partly done (see
[docs/ROADMAP.md](docs/ROADMAP.md)).

### Try it

```bash
git clone https://github.com/Noveltechnologies/stockflow.git && cd stockflow
docker compose up --build        # then open http://localhost:8080
```

Sign in as `inventory@stockflow.local`, password `StockFlow!2026`. The other demo users are in the README.

### Included

- **Identity and access:** administrator-managed users, six roles with a permission matrix, warehouse-scoped
  access, lockout, password policy, password reset by email, TOTP MFA required for administrators, idle sign-out.
- **Settings and audit:** company profile and logo, currency, business time zone, approval thresholds, receipt
  tolerance, default tax rate, numbering, low-stock email; append-only audit log with before/after values.
- **Master data:** two-level categories, units, products, warehouses, suppliers, customers; deactivation checks;
  CSV/Excel export; CSV import with dry run.
- **Inventory:** single posting engine for the immutable ledger and balances, moving weighted average cost,
  reservations, negative stock never allowed, idempotent posting, opening stock, adjustments with approval,
  reversals, transfers with in-transit tracking and variance review, nightly reconciliation (R12).
- **Purchasing:** purchase orders with tax and discount, approval above threshold, partial and full goods
  receipts within tolerance, short-close, cancel; PO and goods receipt note PDFs.
- **Sales:** sales orders with reservation at confirmation, partial and full dispatch, short-close, cancel;
  delivery note PDF.
- **Reporting:** role-aware dashboard, reports R01–R12 with CSV and Excel export, global search, daily low-stock
  digest; transfer note PDF.
- **API:** `/api/v1` REST endpoints for every screen, OpenAPI in Development, rate limiting.
- **Delivery:** one-command demo (`docker compose up`), Docker image, CI with build (`-warnaserror`),
  model-vs-migration check, 322 unit and 460 integration tests on SQL Server 2022, Gitleaks secret scan and a
  compose smoke test; MIT licence.

### Known gaps

- Not deployed to Azure yet; no production secrets, backups or alerts.
- Not yet done: Playwright end-to-end suite, load test, OWASP ZAP scan, accessibility audit, backup-restore
  rehearsal, user acceptance testing.
- Real company data has not been loaded; the release runs on demo data.
- QuestPDF is used under its Community licence (free below USD 1M annual gross revenue).
