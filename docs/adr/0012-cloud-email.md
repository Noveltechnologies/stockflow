# ADR 0012: D12 — Azure App Service, Azure SQL, SMTP

Status: Accepted (2026-12, from docs/requirements/specification-v1.1/06-reports-quality-overview.md)

## Context
The MVP needs a simple managed deployment.

## Decision
A Linux container of `StockFlow.Web` (root `Dockerfile`) on Azure App Service, Azure SQL Database, email via SMTP or a transactional provider (`IEmailSender`, `Smtp` settings). Secrets come from App Service settings / Key Vault (`ConnectionStrings__StockFlow`).

## Consequences
HTTPS/HSTS outside Development; forwarded headers are honoured; health probes use `/health/live` and `/health/ready`.
