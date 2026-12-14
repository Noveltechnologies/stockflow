# Overview, reports, quality and resolution log (spec v1.1, condensed)

## Overview — approved decisions
| # | Decision | Rule |
|---|---|---|
| D1 | Hosting | One ASP.NET Core host serves Blazor (Interactive Server) and /api/v1; cookie authentication. `StockFlow.Api` is a class library of controllers loaded by the `StockFlow.Web` host (C1). |
| D2 | Negative stock, backdating | Never negative. Transaction date is posting time; no backdating. |
| D3 | Reservations | Always on; reserve at SO confirmation, release on dispatch, cancel or close; no backorders. |
| D4 | Costing | Moving weighted average per product, company-wide; unit cost on every transaction. |
| D5 | Tax and currency | One currency; per-line price, discount %, tax %; no tax filing. |
| D6 | Approvals | PO above threshold, all adjustment decreases, increases above threshold, all transfers, transfer variances; no self-approval. |
| D7 | In-transit | Tracked per transfer line; short receipt → Variance Review for acknowledgement (no extra loss posting). |
| D8 | Order rules | One warehouse per order; Warehouse Manager posts receipts and dispatches; no over-receipt by default; edit only in Draft. |
| D9 | Returns | Out of MVP; transaction types 8, 9 reserved; interim via reason-coded adjustments. |
| D10 | Warehouse scope | In MVP through UserWarehouseAccess. |
| D11 | Numbering, TZ, deactivation | PREFIX-YYYY-NNNNN per type, gaps allowed; one business time zone; deactivation blocked while stock or open work exists. |
| D12 | Cloud and email | Azure App Service (container) + Azure SQL; SMTP or transactional provider. |

Assumptions (all editable settings): currency + TZ entered once in Settings, locked after first posting; 50 users/20 concurrent/20 warehouses/20,000 products/500,000 tx a year; password 10+ chars upper/lower/digit, lockout 15 min after 5 failures, 30-min idle sign-out; categories 2 levels; SKU upper-case unique locked after first tx; one billing + one shipping address; low stock per warehouse vs minimum, daily digest + dashboard; PO approval above 5,000, adjustment increase approval above 1,000.

Out of MVP: returns documents, count sessions, bins, multiple UoM, batches/expiry/serials, barcode scanning, backorders, credit limits, price lists, multi-currency, accounting, manufacturing, portals, mobile, multi-company.

## Dashboard
Tiles: Active products (→ product list); Active warehouses in scope (→ warehouse list); Stock value Σ on hand × avg cost (→ R02); Low-stock items pairs below minimum (→ R03); POs awaiting approval (Submitted); POs open for receipt (Approved, Partially Received); SOs awaiting dispatch (Confirmed, Partially Dispatched); Transfers in transit (count and qty, → R07); Adjustments awaiting approval (Submitted); Recent movements last 10 ledger rows (→ R04); Stock by warehouse bar chart of value (→ R02). Tiles hidden without permission. Under 2 s.

## Reports (every report filters by warehouse within scope and, where dated, business-date range; exports CSV and Excel)
| Code | Report | Extra filters | Columns |
|---|---|---|---|
| R01 | Stock on hand | Category, product, active only | SKU, product, warehouse, unit, on hand, reserved, available, in transit (incoming), minimum |
| R02 | Stock valuation | Category | Warehouse, category, SKU, on hand, average cost, value; subtotals by warehouse and category |
| R03 | Low stock | Category | SKU, product, warehouse, available, minimum, shortfall, open PO quantity |
| R04 | Stock movement ledger | Product, transaction type, user | Date/time, document number, type, SKU, warehouse, in, out, balance after, unit cost, user |
| R05 | Product movement summary | Category, product | SKU, warehouse, opening, purchases in, transfers in, adjustments in, dispatches out, transfers out, adjustments out, closing |
| R06 | Adjustments | Reason, status | Number, date, warehouse, reason, SKU, change, value, created by, approved by |
| R07 | Transfers and in transit | Status, source, destination | Number, dates, source, destination, SKU, requested, dispatched, received, variance, variance reason |
| R08 | Purchase orders | Supplier, status | Number, date, supplier, warehouse, status, grand total, ordered qty, received qty, % received |
| R09 | Goods receipts | Supplier | GRN number, date, PO number, supplier, SKU, quantity, unit cost, value |
| R10 | Sales orders | Customer, status | Number, date, customer, warehouse, status, grand total, ordered qty, dispatched qty |
| R11 | Dispatches and cost of goods | Customer | Dispatch number, date, SO number, customer, SKU, quantity, unit cost, cost value |
| R12 | Ledger reconciliation | — | Product, warehouse, balance on hand, ledger sum, difference (must be 0) |

R05: opening = ledger sum before start date; closing = opening + movements in range. R12 restricted to Inventory Managers (Inventory.OpeningStock) and run nightly; non-zero difference raises an alert.

## Printable documents (PDF, server-side, e.g. QuestPDF — licence tier to check)
- Purchase order: company header, PO number/date, supplier, delivery warehouse, lines with price, discount, tax, totals, notes.
- Goods receipt note: GRN number, PO number, supplier delivery note, warehouse, lines received, receiver and time.
- Delivery note: dispatch number, SO number, customer and shipping address, lines and quantities (no prices), carrier ref, signature box.
- Transfer note: transfer number, source and destination, lines with requested and dispatched, dispatcher, signature box.

## Import templates (CSV UTF-8, header row; order: categories, units, products, warehouses, suppliers, customers, opening stock; **bold** = required)
- Categories: **Name**, ParentName
- Units: **Code**, **Name**, AllowsDecimal
- Products: **Sku**, **Name**, **Category**, SubCategory, **UnitCode**, Description, Barcode, MinimumStock, DefaultPurchasePrice, DefaultSalesPrice
- Warehouses: **Code**, **Name**, **AddressLine1**, AddressLine2, **City**, Region, PostalCode, **Country**, ContactPerson, Phone, Email
- Suppliers: **Code**, **Name**, ContactPerson, Phone, Email, address columns, TaxIdentifier
- Customers: **Code**, **Name**, ContactPerson, Phone, Email, Billing address columns, Shipping address columns
- Opening stock: **Sku**, **WarehouseCode**, **Quantity**, **UnitCost** — creates one Opening Stock adjustment per warehouse and posts it.

## Quality targets
Lists/searches 95% < 1.0 s; posting (≤50 lines) 95% < 1.0 s; dashboard < 2 s; reports 12-month 95% < 10 s, exports ≤ 100,000 rows; concurrency: 20 users posting incl. 5 parallel dispatches of same product, no deadlock errors, no negative stock; availability 99.5%; RPO 15 min; RTO 4 h; 80%+ line coverage of Domain and Application, every BR-INV/BR-COST/posting rule tested; CI < 10 min; WCAG 2.1 AA; structured logs with correlation id, live/ready health checks.

## Security, audit, data
- SEC-01 Identity hashing; min 10 chars upper/lower/digit; 10,000 most common passwords rejected.
- SEC-02 Lockout 15 min after 5 failed sign-ins; errors never reveal account existence.
- SEC-03 TOTP MFA mandatory for System Administrators, optional for others; 10 recovery codes (U5).
- SEC-04 Reset links expire after 1 hour and work once.
- SEC-05 Cookie HttpOnly, Secure, SameSite=Lax; idle 30 min; absolute 12 h; deactivating/changing roles ends sessions within 5 min.
- SEC-06 HTTPS + HSTS; anti-forgery on state-changing requests.
- SEC-07 Headers: CSP, X-Content-Type-Options nosniff, frame-ancestors none, Referrer-Policy strict-origin.
- SEC-08 Secrets never in Git.
- SEC-09 App DB identity denied UPDATE/DELETE on ledger and audit tables; migrations under a separate identity.
- SEC-10 Server-side validation; SQL only via EF parameters; no raw HTML of user input.
- SEC-11 Logs never contain passwords, tokens, cookies or full bodies.
- SEC-12 ZAP baseline + dependency audit before go-live.
- AUD-01 Audited: sign-in success/failure, sign-out, password and MFA changes, user/role/permission/warehouse-assignment changes, settings changes, every master-data create/update/(de)activation, every document action, every import.
- AUD-02 Updates record before and after values of changed fields.
- AUD-03 Audit log not editable/deletable through the app; kept 5 years.
- DATA-01/02 Personal data shown only to roles that need it; people deactivated, not deleted.

## Acceptance scenarios (integration tests on real SQL Server)
| ID | Given/when | Then |
|---|---|---|
| AT-01 | 10 on hand at avg 5.00; receipt of 10 at 7.00 posts | On hand 20; avg 6.00; one ledger row +10 at 7.00 |
| AT-02 | SO line of 8 confirmed; dispatch of 5 posts | On hand −5, reserved −5, line reservation 3; SO Partially Dispatched |
| AT-03 | Available 4; SO with lines 3 and 6 confirmed | Fails insufficient_stock naming second line; nothing reserved |
| AT-04 | Available 5; two requests each decreasing 5 at once | Exactly one succeeds; other insufficient_stock; on hand 0 |
| AT-05 | Same post request twice with same Idempotency-Key | One posting, one set of ledger rows; identical responses |
| AT-06 | Posted receipt posted again with new key | 409 already_posted; no change |
| AT-07 | Fault injected after ledger insert during posting | No ledger rows, balances, cost or status change; still Draft |
| AT-08 | Transfer of 10 dispatched, then 8 received | Source −10 at dispatch; destination +8; in transit 10 then 0; Variance Review variance 2 |
| AT-09 | Inactive product added to PO, or on a document at posting | inactive_reference both cases |
| AT-10 | User approves a PO they submitted | 422 self_approval |
| AT-11 | Ordered 100, tolerance 0%, receipt 101; then tolerance 5% receipt 105 | First over_receipt; second accepted |
| AT-12 | Receipt of 10 posted, 8 already dispatched, receipt reversal requested | insufficient_stock |
| AT-13 | 10,000 random valid postings and reversals | Every balance = ledger sum; reserved = open reservations; R12 no difference |
| AT-14 | Warehouse Manager requests a document from unassigned warehouse | 404 |
| AT-15 | PO 4,999.99 and 5,000.01 submitted, threshold 5,000 | First auto-Approved; second Submitted |
| AT-16 | Line qty 3 × 3.3333, disc 10%, tax 15% | Gross 10.00, discount 1.00, net 9.00, tax 1.35, total 10.35 |

## Resolution log highlights
- C1 one host; C7 first migration Identity only; A1 PO approval single level by Inventory Manager/Admin; A4/A5 receipts and dispatches posted by Warehouse Manager (scoped) or Inventory Manager; A7 Closed = short-closed, Fully Received terminal; A8 cancel after partial receipt not allowed → short-close.
- U1 allowedActions on every document response; U2 GET /search; U3 dashboard warehouseId; U4 `setup.CompanySetting.LogoBlobPath nvarchar(400) NULL`; U5 MFA recovery codes.
