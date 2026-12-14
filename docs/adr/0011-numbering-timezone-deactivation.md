# ADR 0011: D11 — Numbering, time zone, deactivation

Status: Accepted (2026-12, from docs/requirements/specification-v1.1/06-reports-quality-overview.md)

## Context
Documents need readable numbers, dates need one business calendar, and master data must not disappear under open work.

## Decision
Numbers are `PREFIX-YYYY-NNNNN` per document type and business year (`IDocumentNumberService`, atomic MERGE on `setup.DocumentSequence`; gaps allowed). One business time zone in `CompanySetting` (`IBusinessClock`); storage is UTC. Deactivation is blocked while stock or open documents exist.

## Consequences
Numbers are assigned when a document is created, inside the same transaction.
