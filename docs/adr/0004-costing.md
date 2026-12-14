# ADR 0004: D4 — Moving weighted average cost

Status: Accepted (2026-12, from docs/requirements/specification-v1.1/06-reports-quality-overview.md)

## Context
Stock valuation and cost of goods need one simple, auditable method.

## Decision
Moving weighted average per product, company-wide, 4 decimals, half away from zero (`AverageCostCalculator`). Every ledger row carries its unit cost. Inbound with nothing on hand takes the posting cost (BR-COST-04); reversal of an inbound removes its cost unless the result would be ≤ 0 or no stock remains (BR-COST-05).

## Consequences
`Product.AverageCost` is updated only by the posting service; reports value stock at average cost.
