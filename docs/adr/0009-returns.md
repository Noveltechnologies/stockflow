# ADR 0009: D9 — Returns out of MVP

Status: Accepted (2026-12, from docs/requirements/specification-v1.1/06-reports-quality-overview.md)

## Context
Customer and supplier returns need their own documents, which the MVP does not have.

## Decision
Out of MVP. Transaction types 8 (CustomerReturn) and 9 (SupplierReturn) are reserved in the enum and check constraints. Interim: reason-coded adjustments.

## Consequences
No return screens or endpoints in the MVP.
