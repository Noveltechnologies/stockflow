# ADR 0006: D6 — Approvals and no self-approval

Status: Accepted (2026-12, from docs/requirements/specification-v1.1/06-reports-quality-overview.md)

## Context
Risky documents need a second person.

## Decision
Approval needed for: POs above `PoApprovalThreshold` (else auto-approved at submit), all adjustment decreases, increases above `AdjustmentApprovalThreshold`, all transfers, and transfer variances. The approver may not be the creator or submitter (variance: not the receiver) → `self_approval` (422).

## Consequences
Rules live in domain behaviour methods; `allowedActions` hides approve/reject for the creator. Approver badges in the nav come from `INavBadgeService`.
