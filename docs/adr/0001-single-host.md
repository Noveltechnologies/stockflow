# ADR 0001: D1 — One host for UI and API

Status: Accepted (2026-12, from docs/requirements/specification-v1.1/06-reports-quality-overview.md)

## Context
The UI and the API must share authentication, authorization and business services without duplicating them or adding a network hop.

## Decision
`StockFlow.Web` (Blazor Web App, Interactive Server) is the only executable. It hosts `/api/v1` controllers from the `StockFlow.Api` class library (`AddControllers().AddApplicationPart`, resolution C1). Pages call Application service interfaces in-process; external clients use the REST API. Both use the same cookie authentication, policies, guard and services.

## Consequences
One deployment unit, one auth cookie, one pipeline (health, Swagger in Development, exception handling, correlation id, rate limiting, security headers). The API must never call itself over HTTP. `StockFlow.Api` references Application only; Infrastructure is wired by the Web host.
