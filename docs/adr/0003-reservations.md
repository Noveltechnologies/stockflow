# ADR 0003: D3 — Reservations always on

Status: Accepted (2026-12, from docs/requirements/specification-v1.1/06-reports-quality-overview.md)

## Context
Confirmed sales orders must not be promised stock that another order takes.

## Decision
Every SO line is reserved at confirmation (all lines or none, BR-SAL-03), released on dispatch, cancel or short-close. No backorders.

## Consequences
`SalesOrderItem.QuantityReserved` and `InventoryBalance.QuantityReserved` move together inside the posting/confirmation transaction; available = on hand − reserved.
