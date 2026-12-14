# Workflows and state machines (spec v1.1)

Status changes only through these actions; no free status edit. Any action not listed for a status → HTTP 422 `invalid_transition`. Every transition is audited.

## Purchase order
| Action | From | To | Permission | Effects |
|---|---|---|---|---|
| Create, edit, delete | — / Draft | Draft | PurchaseOrders.Create | Number allocated on first save |
| Submit | Draft | Approved if total ≤ threshold, else Submitted | PurchaseOrders.Create | Totals frozen; auto-approval audited |
| Approve | Submitted | Approved | PurchaseOrders.Approve | Not creator or submitter |
| Reject | Submitted | Draft | PurchaseOrders.Approve | Reason required |
| Post goods receipt | Approved, Partially Received | Partially / Fully Received | GoodsReceipts.Post | Stock in, average cost updated |
| Reverse goods receipt | Partially / Fully Received | Approved or Partially Received | Reversals.Post | Offsetting ledger rows |
| Cancel | Draft, Submitted, Approved (no receipts) | Cancelled | PurchaseOrders.Create | Reason required |
| Short-close | Partially Received | Closed | PurchaseOrders.Approve | Reason required |

## Sales order
| Action | From | To | Permission | Effects |
|---|---|---|---|---|
| Create, edit, delete | — / Draft | Draft | SalesOrders.Create | Shipping address copied |
| Confirm | Draft | Confirmed | SalesOrders.Confirm | All lines reserved or none |
| Post dispatch | Confirmed, Partially Dispatched | Partially / Fully Dispatched | SalesDispatches.Post | On hand and reserved reduced |
| Reverse dispatch | Partially / Fully Dispatched | Confirmed or Partially Dispatched | Reversals.Post | Stock and reservation restored |
| Cancel | Draft, Confirmed (no dispatches) | Cancelled | SalesOrders.Confirm | Reservations released |
| Short-close | Partially Dispatched | Closed | SalesOrders.Confirm | Remaining reservations released |

## Stock transfer
| Action | From | To | Permission | Effects |
|---|---|---|---|---|
| Create, edit, delete | — / Draft | Draft | Transfers.Create | Source in scope |
| Submit | Draft | Submitted | Transfers.Create | — |
| Approve | Submitted | Approved | Transfers.Approve | Not the requester |
| Reject | Submitted | Draft | Transfers.Approve | Reason required |
| Dispatch | Approved | In Transit | Transfers.Dispatch | Transfer Out posted at source |
| Receive | In Transit | Received, or Variance Review if short | Transfers.Receive | Transfer In posted at destination |
| Acknowledge variance | Variance Review | Received | Transfers.Approve | Not the receiver; no stock change |
| Cancel | Draft, Submitted, Approved | Cancelled | Transfers.Create | Reason required |

## Stock adjustment
| Action | From | To | Permission | Effects |
|---|---|---|---|---|
| Create, edit, delete | — / Draft | Draft | Adjustments.Create (Inventory.OpeningStock for opening stock) | On hand snapshot shown per line |
| Submit | Draft | Posted if no approval needed, else Submitted | Adjustments.Create | BR-ADJ-03 decides |
| Approve | Submitted | Posted | Adjustments.Approve | Posting runs; not the creator |
| Reject | Submitted | Draft | Adjustments.Approve | Reason required |
| Reverse | Posted | Reversed | Reversals.Post | Offsetting ledger rows |
| Cancel | Draft, Submitted | Cancelled | Adjustments.Create | — |

## Goods receipt and sales dispatch
Child documents with three statuses: Draft (being entered), Posted (stock changed, immutable), Reversed. Posting and reversing are the only actions after creation.
