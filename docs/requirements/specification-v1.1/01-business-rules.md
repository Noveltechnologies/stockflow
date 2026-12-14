# Business rules (requirements spec v1.1, tab "Business rules")

Source: https://claude.ai/artifact/1SbHiWrVpxQrVZAieYcXBC (copied verbatim 2026-12-14). Every rule is enforced on the server; the UI may mirror it but never replaces it.

## General
| ID | Rule |
|---|---|
| BR-GEN-01 | All timestamps stored in UTC (`datetime2(3)`). Dates shown, filtered and grouped by business day in the business time zone from Settings. |
| BR-GEN-02 | Document numbers `PREFIX-YYYY-NNNNN` (PO, SO, GRN, DSP, TRF, ADJ). Allocated when the document is first saved; year = business-time-zone year; gaps allowed. |
| BR-GEN-03 | Records referenced by any posted transaction are never physically deleted. Draft documents never submitted may be deleted by their creator. |
| BR-GEN-04 | Every create, update, deactivation and document action writes an audit entry in the same DB transaction as the change. |
| BR-GEN-05 | No user may approve a document they created or submitted. |
| BR-GEN-06 | Every editable record carries a row version. Update with stale version → HTTP 409, nothing changes. |
| BR-GEN-07 | Quantities up to 4 decimals, > 0 on document lines. Unit with `AllowsDecimal = false` accepts whole numbers only. |
| BR-GEN-08 | Prices 4 decimals, amounts 2. Each line amount rounded half away from zero; header totals are sums of rounded line amounts. |
| BR-GEN-09 | A user can create or act on documents only for warehouses in their scope. |

## Master data
| ID | Rule |
|---|---|
| BR-MD-01 | SKU: 1–50 chars from A–Z, 0–9, hyphen, underscore, dot; stored upper-case; unique; cannot change after product's first transaction. |
| BR-MD-02 | Barcode optional, unique when present. |
| BR-MD-03 | Product needs name, active category, active unit. Minimum stock ≥ 0. Unit cannot change after first transaction. |
| BR-MD-04 | Categories at most two levels. Name unique within parent. Category with active products or active sub-categories cannot be deactivated. |
| BR-MD-05 | Warehouse codes (2–20 chars), supplier codes and customer codes unique within their own type. |
| BR-MD-06 | Product cannot be deactivated while it has stock on hand in any warehouse or appears on an open PO, SO, transfer or adjustment. |
| BR-MD-07 | Warehouse cannot be deactivated while any product has stock there or any open document (incl. in-transit transfer) references it. |
| BR-MD-08 | Supplier cannot be deactivated while it has open POs; customer while it has open SOs. |
| BR-MD-09 | Inactive records cannot be chosen on new documents and are rejected by the API. No override. |
| BR-MD-10 | CSV import: UTF-8, ≤ 10,000 rows a file. Dry run validates every row, returns row-level error list; commit all-or-nothing. |

"Open" = any status other than Cancelled, Closed, Fully Received, Fully Dispatched, Received or Posted.

## Inventory and posting
| ID | Rule |
|---|---|
| BR-INV-01 | Only the posting service writes `StockTransaction` rows or changes `InventoryBalance`. No controller, page or other service does. |
| BR-INV-02 | A posting is atomic: ledger rows, balance changes, average-cost update, document status change and audit entry commit together or not at all. |
| BR-INV-03 | A source document is posted at most once (unique source type+id on `StockPosting`). Posting endpoints require an `Idempotency-Key`; a repeated key returns the first result without posting again. |
| BR-INV-04 | On hand and available can never be negative. A decrease of q needs on hand − reserved ≥ q, except a sales dispatch, which consumes its own reservation and needs on hand ≥ q and that line's reservation ≥ q. |
| BR-INV-05 | Product and warehouse must both be active when a posting runs. |
| BR-INV-06 | Posted ledger rows never edited/deleted. Correction = reversal that offsets the original exactly and references it. A posting can be reversed once; the reversal must satisfy BR-INV-04. |
| BR-INV-07 | A balance row is created on the first posting for a product+warehouse. |
| BR-INV-08 | Ledger is authoritative: on hand = sum of ledger quantities. Reconciliation report + automated test check this. |
| BR-INV-09 | Reserved = sum of unfulfilled reservations on SOs in Confirmed or Partially Dispatched. |
| BR-INV-10 | Low stock: minimum stock > 0 and available < minimum (per warehouse). |
| BR-INV-11 | In transit for a product = dispatched qty on transfers in In Transit. Belongs to no warehouse's on hand; reported separately. |

Available = OnHand − Reserved. Closing(period) = Opening(period) + ΣIn − ΣOut.

## Costing
| ID | Rule |
|---|---|
| BR-COST-01 | One moving weighted average cost per product across all warehouses. Changes only on postings that bring new cost: purchase receipts and opening stock. |
| BR-COST-02 | Outbound postings (dispatches, adjustment decreases, transfer out) and adjustment increases record the current average cost as unit cost. Transfers do not change the average. |
| BR-COST-03 | Receipt unit cost = PO line net unit price before tax: unit price × (1 − discount %). |
| BR-COST-04 | If total on hand across all warehouses is 0 before an inbound posting, new average = that posting's unit cost. |
| BR-COST-05 | Reversing a receipt removes its quantity and cost from the average. If no stock remains, or result ≤ 0, average stays unchanged. |
| BR-COST-06 | Stock value = on hand × average cost, summed. |

A_new = (Q·A + q·c) / (Q + q), Q = total on hand across warehouses before, A = old average. Average stored with 4 decimals. Product row locked (UPDLOCK) for the update.

## Purchasing
| ID | Rule |
|---|---|
| BR-PUR-01 | PO has one active supplier and one active receiving warehouse in the creator's scope. |
| BR-PUR-02 | Lines: active product, qty > 0, unit price ≥ 0, discount 0–100 %, tax 0–100 % (default from Settings). One line per product. |
| BR-PUR-03 | PO edited only in Draft. Rejected PO returns to Draft with mandatory reason. |
| BR-PUR-04 | On submit, grand total ≤ approval threshold → approved automatically (audited as auto-approval); above → waits in Submitted. |
| BR-PUR-05 | Approver needs PurchaseOrders.Approve; cannot be creator or submitter. |
| BR-PUR-06 | Goods receipts only in Approved or Partially Received, into the PO's warehouse, for lines of that PO. |
| BR-PUR-07 | Cumulative received on a line ≤ ordered × (1 + receipt tolerance %). Tolerance default 0 %. |
| BR-PUR-08 | After a receipt posts: Fully Received if every line received in full, else Partially Received. |
| BR-PUR-09 | Cancel allowed from Draft, Submitted or Approved with no receipts, with a reason. |
| BR-PUR-10 | Short-close moves Partially Received → Closed with a reason; no further receipts. |
| BR-PUR-11 | Goods receipt reversible by an Inventory Manager while PO is not Closed and stock allows (BR-INV-04); PO received quantities and status recalculated. |
| BR-PUR-12 | Receipt may record supplier delivery note number. |

Totals (purchase and sales): Gross = Qty × UnitPrice; Discount = round(Gross × Disc%); Net = Gross − Discount; Tax = round(Net × Tax%); LineTotal = Net + Tax. Order sub-total, discount, tax, grand total = sums of rounded line values. (Sub-total = Σ Gross.)

## Sales and reservations
| ID | Rule |
|---|---|
| BR-SAL-01 | SO has one active customer and one active warehouse in creator's scope; one line per product; same line rules and totals as purchasing. |
| BR-SAL-02 | SO edited only in Draft. Customer shipping address copied onto the order, editable in Draft. |
| BR-SAL-03 | Confirm checks available covers every line at the order's warehouse and reserves all lines in one transaction. Any line short → nothing reserved, response lists short lines. No backorders. |
| BR-SAL-04 | Confirm needs SalesOrders.Confirm. No approval step. |
| BR-SAL-05 | Dispatches allowed in Confirmed or Partially Dispatched. Line dispatch qty ≤ remaining reservation. Posting lowers on hand and reserved by same amount. |
| BR-SAL-06 | After dispatch posts: Fully Dispatched if every line dispatched in full, else Partially Dispatched. |
| BR-SAL-07 | Cancel from Draft or Confirmed with no dispatches, with reason; releases all reservations. |
| BR-SAL-08 | Short-close moves Partially Dispatched → Closed with reason; releases remaining reservations. |
| BR-SAL-09 | Dispatch reversible by an Inventory Manager while order not Closed. Quantity returns to on hand and to the line's reservation; status recalculated. |
| BR-SAL-10 | Each dispatch line records average cost at posting as unit cost (COGS). |

## Transfers
| ID | Rule |
|---|---|
| BR-TRF-01 | Source ≠ destination, both active. Requester needs source in scope. |
| BR-TRF-02 | One line per product, qty > 0. Editable only in Draft. |
| BR-TRF-03 | Submitted transfer approved/rejected by user with Transfers.Approve who is not the requester. Rejection → Draft with reason. Approval does not reserve stock. |
| BR-TRF-04 | Dispatch by user with Transfers.Dispatch and source in scope. Each line's dispatched ≤ requested and ≤ available at source; undispatched remainder dropped. Posting writes Transfer Out at current average cost → In Transit. |
| BR-TRF-05 | Receipt by user with Transfers.Receive and destination in scope. Received ≤ dispatched. Posting writes Transfer In at the dispatch unit cost. |
| BR-TRF-06 | All received in full → Received. Otherwise Variance Review, shortfall stored per line with mandatory reason; no further stock change. |
| BR-TRF-07 | Inventory Manager acknowledges variance (Transfers.Approve, not the receiver) → Received. Variances appear in adjustments and transfers reports. |
| BR-TRF-08 | Cancel only before dispatch. In-transit cannot be cancelled. |

## Adjustments
| ID | Rule |
|---|---|
| BR-ADJ-01 | One warehouse in user's scope, one reason code. Reason Other requires a note. |
| BR-ADJ-02 | Each line entered as counted quantity or signed change. Counted line change computed at posting = counted − on hand at that moment; approver sees on hand captured at submit and a warning if it has moved. |
| BR-ADJ-03 | Approval required when any line decreases stock, or increase value (Σ change × average cost) exceeds threshold in Settings. Otherwise submit posts immediately. |
| BR-ADJ-04 | Approver needs Adjustments.Approve and cannot be the creator. |
| BR-ADJ-05 | Increase lines costed at current average. If product has no average yet (never received), a unit cost must be entered and is used as the average (BR-COST-04). |
| BR-ADJ-06 | Opening stock = adjustment with reason Opening Stock: increases only, unit cost required, only where product+warehouse have no earlier transactions, needs Inventory.OpeningStock, posts without approval. |
| BR-ADJ-07 | Decreases checked against BR-INV-04 at posting, not only at submit. |

Reason codes: Opening Stock, Count Correction, Damaged, Expired, Lost or Stolen, Found, Customer Return (interim), Supplier Return (interim), Other.
