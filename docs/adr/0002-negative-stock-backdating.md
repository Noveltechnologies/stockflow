# ADR 0002: D2 — No negative stock, no backdating

Status: Accepted (2026-12, from docs/requirements/specification-v1.1/06-reports-quality-overview.md)

## Context
Stock must never go below zero and history must not be rewritten.

## Decision
`QuantityOnHand >= 0` and `0 <= QuantityReserved <= QuantityOnHand` are enforced by check constraints and by the posting service (insufficient_stock, 422). A transaction's date is its posting time (UTC); there is no backdating.

## Consequences
Corrections are compensating postings (reversals). Concurrent decreases rely on row versions/locking in the posting service (AT-04).
