# ADR 0010: D10 — Warehouse scope in MVP

Status: Accepted (2026-12, from docs/requirements/specification-v1.1/06-reports-quality-overview.md)

## Context
Warehouse staff must only see and act on their own warehouses.

## Decision
`identity.UserWarehouseAccess` lists a user's warehouses. System Administrator, Inventory Manager and Viewer see all warehouses. Lists filter with `InScope`/`InScopeAny`; a single record outside scope returns 404 (`IAuthorizationGuard.RequireWarehouse`) so its existence is not revealed.

## Consequences
Every warehouse-bound query and action must apply scope; integration tests check the 404 path.
