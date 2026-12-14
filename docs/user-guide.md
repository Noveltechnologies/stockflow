# StockFlow user guide

One section per role. Each role sees only the menu items and buttons its permissions allow, and Warehouse,
Purchase and Sales Managers see only the warehouses assigned to them. Everything you do is recorded in the
audit log.

**For everyone**

- **Sign in** at `/sign-in`. After 5 wrong passwords the account locks for 15 minutes; use *Forgot password?* for
  a reset link (valid for 1 hour). You are signed out after 30 minutes without activity.
- **Dashboard** (`/`) shows stock value, low-stock count and the work waiting for you. Click a tile to open the
  matching list. Use the warehouse picker to look at one warehouse.
- **Global search** (top bar): type a document number (`PO-2026-…`), SKU or name. Press Enter to open the
  first result, or pick one from the list.
- **Lists** have tabs, filters and a search box. Filters stay in the address bar, so you can bookmark or share a
  filtered list. Use *Export* for CSV or Excel.
- **Document pages** show only the actions you may take now (for example *Approve*). The *History* tab shows who
  did what and when.
- **My account** (user menu): change your password and set up an authenticator app.

## System Administrator

You run the system. You do not process stock documents.

1. **First sign-in:** you must set up an authenticator app (`/account/mfa`). Keep the recovery codes safe.
2. **Users** (`/admin/users`): create users, assign a role and their warehouses, deactivate leavers (their
   sessions end within 5 minutes), send password resets.
3. **Roles** (`/admin/roles`): review or adjust the permission matrix.
4. **Settings** (`/admin/settings`): company name and logo, currency, business time zone, PO approval threshold,
   adjustment approval threshold, receipt tolerance, default tax rate, low-stock email time and recipients.
5. **Master data:** warehouses, products, categories, units, suppliers, customers. A record that is still in use
   cannot be deactivated; the page tells you why.
6. **Imports** (`/imports`): download a template, upload a CSV, check the dry run, then commit.
7. **Audit log** (`/admin/audit`): filter by user, action, record or date; open a row to compare before and after.

## Inventory Manager

You own stock accuracy in all warehouses.

- **Approvals:** Dashboard tiles, or *Purchase orders › Awaiting approval*, *Adjustments › To approve* and
  *Transfers › Awaiting approval*. You cannot approve a document you created or submitted.
- **Opening stock:** *Adjustments › New adjustment* with reason *Opening stock* (enter a unit cost), or
  *Imports › Opening stock*. It posts without approval.
- **Variance review:** *Transfers › Variance review*. Read the receiver's reason, then *Acknowledge variance*.
- **Reversals:** a posted goods receipt, dispatch or adjustment entered by mistake can be reversed from its page
  (*Reverse*, with a reason). Stock and average cost are restored.
- **Short-close:** close a partly received PO that will not be completed (*Short-close*, with a reason).
- **Checks:** *Low stock* (`/inventory/low-stock`) to plan purchases; *Reports › R12 Ledger reconciliation*
  should always show zero differences (a nightly job checks it too).

## Warehouse Manager

You run your warehouse's stock movements.

- **Receive goods:** open the PO (*Purchase orders › Open for receipt*), click *Receive goods*, enter the
  quantities (*Fill outstanding* fills everything still due), add the supplier's delivery note number, then *Post*. Print
  the goods receipt note from the receipt page.
- **Dispatch orders:** *Sales orders › Awaiting dispatch*, open the order, *Dispatch goods*, enter quantities (*Fill all*) and
  the carrier reference, *Post*, then *Print delivery note*.
- **Transfers:** *Transfers › New transfer* (from your warehouse), add products, *Submit*. After approval,
  *Dispatch* from the transfer page and print the transfer note. At the receiving warehouse, open *In transit* or
  *Transfers › In transit* and *Receive*; give a reason for any shortfall.
- **Adjustments:** *Adjustments › New adjustment*. Choose a reason; enter a change or a counted quantity. Small
  increases post at once; decreases and large increases go to the Inventory Manager for approval.
- **Stock questions:** *Stock on hand* (`/inventory`), *Movements* (`/inventory/movements`) and the product page.

## Purchase Manager

You buy stock for your warehouses.

- **Suppliers** (`/suppliers`): add and maintain suppliers; the supplier page lists their purchase orders.
- **Raise a PO:** *Purchase orders › New purchase order* (or *Create purchase order* on a low-stock row). Pick supplier
  and warehouse, add lines, *Save draft*, then *Submit*. Orders up to the approval threshold are approved
  automatically; larger ones wait for the Inventory Manager. A rejected PO returns to *Drafts* with the reason.
- **Send the PO:** *Print* on the PO page gives the PDF for the supplier.
- **Follow up:** *Open for receipt* shows what is still expected; the % received column shows progress.
  Cancel an order that has not been received (*Cancel*, with a reason).

## Sales Manager

You sell from your warehouses.

- **Customers** (`/customers`): add and maintain customers and shipping addresses.
- **Take an order:** *Sales orders › New sales order*. Pick customer and warehouse, add lines (available stock is
  shown), *Save draft*.
- **Confirm:** *Confirm and reserve* reserves stock for every line. If any line is short, nothing is reserved and
  the order stays a draft; reduce the quantity or wait for stock.
- **Follow up:** *Awaiting dispatch* shows confirmed orders; the warehouse dispatches them. Cancel a confirmed
  order to release its reservation, or close a partly dispatched order the customer no longer needs.

## Viewer

You can look at everything in all warehouses but change nothing: dashboard, stock, movements, documents and
their PDFs, and reports with export (*Reports*, pick a report, set filters, *Run*, then *Export*).
