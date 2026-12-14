# ADR 0008: D8 — Order rules

Status: Accepted (2026-12, from docs/requirements/specification-v1.1/06-reports-quality-overview.md)

## Context
Orders must be simple to reason about in a multi-warehouse company.

## Decision
One warehouse per order. Warehouse Managers (scoped) or Inventory Managers post receipts and dispatches. No over-receipt beyond `ReceiptTolerancePercent` (default 0) → `over_receipt`. Documents are editable only in Draft; cancel after a partial receipt/dispatch is not allowed — short-close instead.

## Consequences
Workflow tables in `StockFlow.Domain.Workflows` are the single source of truth for status rules.
