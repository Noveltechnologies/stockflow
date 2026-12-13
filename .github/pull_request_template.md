## What and why

<!-- Backlog item / screen (e.g. S-12) and business rules (BR-…) covered. -->

## Definition of Done

- [ ] `dotnet build` has no errors or new warnings
- [ ] `dotnet test` is green (unit, architecture and integration)
- [ ] No schema change or migration in this branch (needed changes are reported instead) and `dotnet ef migrations has-pending-model-changes` is clean
- [ ] Every endpoint has `[HasPermission]`; every page has `[Authorize(Policy = …)]`; warehouse-scoped reads use `InScope`, single records out of scope return 404
- [ ] State changes go through domain behaviour methods (no direct `Status` writes) and return `allowedActions`
- [ ] Every create/update/delete/state change writes an audit entry in the same transaction
- [ ] Posting/approval actions require `Idempotency-Key` and the UI sends one key per confirmation
- [ ] Concurrency: updates send `rowVersion`; 409 `version_conflict` is shown with a reload option
- [ ] Lists use server paging (25/50/100), sorting, URL-synced filters, empty and no-results states
- [ ] Error messages match the UI specification; no stack traces or SQL reach the client
- [ ] Integration tests cover permission granted/forbidden, scope 404 and the main rule violations
- [ ] Screens checked by signing in as each relevant demo role
- [ ] Docs updated if behaviour or conventions changed

## Screenshots / notes
