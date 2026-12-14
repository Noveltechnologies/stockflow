# ADR 0005: D5 — One currency, per-line discount and tax

Status: Accepted (2026-12, from docs/requirements/specification-v1.1/06-reports-quality-overview.md)

## Context
The MVP sells and buys in one currency with simple line-level tax.

## Decision
Company currency in `CompanySetting`. Each PO/SO line has price, discount % and tax %. Line and header totals follow `TotalsCalculator` (each amount rounded to 2 decimals half away from zero; header = sum of rounded lines, AT-16). No tax filing.

## Consequences
The UI preview and the server use the same calculator; totals are recalculated on save and frozen at submit/confirm.
