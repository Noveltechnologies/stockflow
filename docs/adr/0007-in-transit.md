# ADR 0007: D7 — In-transit per transfer line

Status: Accepted (2026-12, from docs/requirements/specification-v1.1/06-reports-quality-overview.md)

## Context
Stock between warehouses must stay visible and short receipts must be acknowledged.

## Decision
Dispatch posts Transfer Out at the source; receipt posts Transfer In at the destination. In-transit = dispatched − received per line. A short receipt moves the transfer to Variance Review; someone other than the receiver acknowledges it (no extra loss posting).

## Consequences
The in-transit report reads transfer lines, not a virtual warehouse.
