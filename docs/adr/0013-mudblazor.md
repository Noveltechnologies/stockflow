# ADR 0013: MudBlazor as the UI component library

Status: Accepted (2026-12)

## Context
The UI specification v1.0 needs data grids with server paging, dialogs, autocomplete pickers, date range
pickers, snackbars and a mini (240→64 px) navigation drawer, styled with the spec's tokens. Building these
by hand would cost weeks and give uneven accessibility.

## Decision
Use **MudBlazor 9.15.0** (targets net10.0). It is the only third-party UI package. The theme is built from the
spec tokens in `StockFlow.Web/Services/ThemeTokens.cs` (primary #1F5FD1, background #F6F7F9, borders #E2E5EA,
radius 6/8 px, 56 px app bar, Inter/system font). Feature screens use the shared wrappers in
`Components/Shared/` (SfDataGrid, FilterBar, ConfirmDialog, pickers, ...) rather than raw MudBlazor where a
wrapper exists, so behaviour stays consistent. Static SSR pages (sign-in, error) use plain HTML + `app.css`.

## Consequences
- Upgrades are deliberate: pin the version, re-run the UI smoke checks, record the new version here.
- MudBlazor transitively references Microsoft.AspNetCore.Components.Web 10.0.1; the host and test projects
  use the shared ASP.NET framework so those framework packages are pruned (no vulnerable 10.0.1 assemblies).
- CSP allows `'unsafe-inline'` styles only (MudBlazor sets inline styles); scripts stay `'self'`.
