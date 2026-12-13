# Feature module guide

How to add a feature module (e.g. Purchasing, Transfers, Products) on top of the A1 backbone. Feature
branches **only add files in their own folders**. The shared backbone (DbContext, entities, migrations,
shared components, Program.cs) is owned by the backbone; if you need a change there, **report it instead
of making it** (see "Rules" at the end).

## 1. Folder layout

Use the module name as the folder in every layer (examples for Purchasing):

```
src/StockFlow.Application/Purchasing/      IPurchaseOrderService.cs, PurchaseOrderService.cs, Dtos.cs, Validators
src/StockFlow.Api/Controllers/Purchasing/  PurchaseOrdersController.cs
src/StockFlow.Web/Components/Pages/Purchasing/  PurchaseOrderList.razor, PurchaseOrderDetail.razor, PurchaseOrderEdit.razor
tests/StockFlow.UnitTests/Purchasing/
tests/StockFlow.IntegrationTests/Purchasing/
```

Stock postings (anything that writes `StockTransactions`, `InventoryBalances` or `StockPostings`) live **only**
in `src/StockFlow.Application/Inventory/Posting/`. An architecture test fails the build otherwise.

Domain entities, enums, workflows and calculators already exist in `StockFlow.Domain` for all 30 tables. Do not
add entities or change configurations in a feature branch.

## 2. Services: interface + implementation, auto-registered

```csharp
namespace StockFlow.Application.Purchasing;

public interface IPurchaseOrderService
{
    Task<PagedResult<PurchaseOrderListItemDto>> ListAsync(PurchaseOrderFilter filter, PageRequest page, CancellationToken ct = default);
    Task<PurchaseOrderDto> GetAsync(int id, CancellationToken ct = default);
    Task<PurchaseOrderDto> CreateAsync(PurchaseOrderSaveRequest request, CancellationToken ct = default);
    Task<PurchaseOrderDto> ApproveAsync(int id, byte[] rowVersion, CancellationToken ct = default);
}

public sealed class PurchaseOrderService(IStockFlowDbContext db, ICurrentUser user, IAuthorizationGuard guard,
    IAuditWriter audit, IDocumentNumberService numbers, IBusinessClock clock) : IPurchaseOrderService { ... }
```

Any non-abstract Application class whose name ends in **`Service`** is registered **Scoped** against each of its
`StockFlow.Application.*` interfaces (`AddConventionalServices`). No DI edits needed. Pages and controllers
depend on the interface only; never on `DbContext` (architecture tests check this).

**Operation scopes.** When a page or controller calls a service interface, it gets a proxy and each call runs
in its own DI scope with its own DbContext. The caller's user is carried over. This is what makes Blazor Server
safe: a circuit is one long-lived scope, and layout, nav badges and page load at the same time. Consequences:
- One service method = one unit of work. Do the whole operation (load, change, audit, `SaveChangesAsync`) inside
  one method; do not split a transaction across several calls from a page.
- Inside a service, injected services (other `…Service`s, `IAuditWriter`, `IDocumentNumberService`, …) are the
  real implementations and share the same DbContext and transaction.
- Return DTOs, never entities or `IQueryable` (the scope is disposed when the call returns).
- Services that change roles, permissions, warehouse access or a user's active flag must call
  `IUserAccessService.Invalidate(userId)` (or `InvalidateAll()` after a role's permissions change); access is
  cached process-wide for 5 minutes.

## 3. DTO naming

| Shape | Name |
|---|---|
| List row | `XxxListItemDto` |
| Detail (with lines, `allowedActions`, `rowVersion`) | `XxxDto` (implements `IHasAllowedActions`) |
| Create/update body | `XxxSaveRequest` (one record for both when identical) |
| Action body (reason etc.) | `XxxRejectRequest`, `ReasonRequest` |
| List filter | `XxxFilter` (bind with `[FromQuery]`) |
| Lookup | reuse `ProductLookupDto`, `PartnerLookupDto`, `WarehouseRefDto` |

Return `rowVersion` (`byte[]`, base64 in JSON) on every editable DTO; accept it back on update/actions and call
`db.SetOriginalRowVersion(entity, request.RowVersion)` so stale writes raise 409 `version_conflict`.

## 4. Permission and warehouse scope (both, every time)

- In services: `guard.Require(Permissions.PurchaseOrdersApprove)` → 403 `forbidden`;
  `guard.RequireWarehouse(po.WarehouseId)` or `guard.Require(permission, warehouseId)` → 404 `not_found` when out of scope.
- Lists: `db.PurchaseOrders.InScope(user, p => p.WarehouseId)`; transfers: `InScopeAny(user, t => t.SourceWarehouseId, t => t.DestinationWarehouseId)`.
- Single records: `await query.Where(x => x.Id == id).FirstOrNotFoundAsync(ct)`, then the scope check.
- Controllers: `[HasPermission(Permissions.X)]` on every action (the controller base already requires authentication).
- Pages: `@attribute [Authorize(Policy = Permissions.X)]` (pages folder already has `[Authorize]`).
- Users with all warehouses: System Administrator, Inventory Manager, Viewer (`ICurrentUser.HasAllWarehouses`).

## 5. State changes, allowedActions

Call the entity's behaviour method (`po.Approve(user.RequireUserId(), clock.UtcNow)`); never assign `Status`
(setters are private; a test checks). Methods throw `DomainException` with `invalid_transition` / `self_approval`,
mapped to 422 automatically.

Every document DTO returns `allowedActions` (U1), built from the same workflow table:

```csharp
dto.AllowedActions = AllowedActions.For(PurchaseOrderWorkflow.Instance, po.Status, user, inScope: true)
    .Add(DocumentActions.Edit, Permissions.PurchaseOrdersCreate)
    .Add(DocumentActions.Approve, Permissions.PurchaseOrdersApprove, rule: () => po.CreatedBy != user.UserId && po.SubmittedBy != user.UserId)
    .Add(DocumentActions.CreateReceipt, Permissions.GoodsReceiptsPost)
    .Build();
```

## 6. Audit (same transaction)

Every create, update, delete and state change writes an audit row before `SaveChangesAsync`:

```csharp
audit.Write(AuditActions.Create, "PurchaseOrder", po.PurchaseOrderId.ToString(), $"{po.PoNumber} created");
audit.WriteUpdate(product, "Product", product.ProductId.ToString(), $"{product.Sku} updated"); // diffs modified fields
await db.SaveChangesAsync(ct);
```

For new entities whose id is generated, save first inside `db.ExecuteInTransactionAsync(...)`, then write the
audit row and save again in the same transaction. Created/Modified columns are stamped by the interceptor.

## 7. Numbering

`var number = await numbers.NextAsync(DocumentType.PO, ct);` → `PO-2026-00001` (per type and business year,
gaps allowed). Call it inside the transaction that inserts the document.

## 8. Transactions and idempotency

The DbContext has retry-on-failure, so explicit transactions must go through
`await db.ExecuteInTransactionAsync(async ct => { ... }, ct)` (reuses an outer transaction if one is open).

Posting/approval/confirmation endpoints require an `Idempotency-Key` header:

```csharp
[HttpPost("{id:int}/post")]
[HasPermission(Permissions.GoodsReceiptsPost)]
[RequiresIdempotencyKey]                                  // 400 validation_failed if missing or not a UUID
public async Task<IActionResult> Post(int id, PostRequest body, CancellationToken ct) =>
    OkEnvelope(await receipts.PostAsync(id, body, IdempotencyKey, ct));
```

In the service: `TryGetAsync(key, endpoint, hash)` returns the stored response for a replay, throws 422
`idempotency_mismatch` for a different user/endpoint/body; `Save(...)` inside the same transaction.

## 9. Controllers: thin, wrapped

Derive from `ApiControllerBase` (`[ApiController]`, `[Authorize]`, route prefix `api/v1/`). Return
`OkEnvelope(data)`, `ListEnvelope(pagedResult)` (→ `{items,page,pageSize,totalCount}`) or
`CreatedEnvelope(location, data)`. Bind paging with `[FromQuery] PageRequest page` (default 25, max 100,
`sort=field` / `sort=-field`, `search=`). Throw `AppException.*` / let domain exceptions bubble — the global
handler writes `{success:false,message,errors:[{code,field,detail}],traceId}` with the right status.
Never catch and hide exceptions; never return stack traces.

## 10. Pages and shared components (`Components/Shared/`)

| Component | Use |
|---|---|
| `PageHeader` | Title, breadcrumbs, `StatusBadge`, `KeyFacts` (`<KeyFact Label= Value=/>`), `Actions` slot |
| `SfDataGrid<T>` | Lists: `Load="(req, ct) => Service.ListAsync(filter, req, ct)"`, `Columns`, `OnRowClick`, `Search`, `HasFilters`, `OnClearFilters`, `EmptyContent`, `ExportContent`; page/pageSize kept in URL; call `Reload()` after filters change |
| `FilterBar` | Search box (+ optional date range) synced to URL `search`, `from`, `to`; put filter controls in `ChildContent`, list their query keys in `ExtraKeys` |
| `ActionBar` | Renders buttons for `allowedActions` (`Allowed`, `Primary`, `OnAction`) |
| `ConfirmDialog.ShowAsync(dialogs, new ConfirmOptions(...))` | Confirmation with optional reason; returns `ConfirmContext(Reason, IdempotencyKey)` |
| `QuantityInput`, `MoneyInput` | Right-aligned numeric inputs (decimals, units, currency) |
| `ProductPicker`, `PartnerPicker` (`Kind`), `WarehouseSelect` | Lookups via `IProductLookupService`, `IPartnerLookupService`, `IWarehouseLookupService` (scope-aware) |
| `LineItemsEditor` + `TotalsPanel` | Order lines with live totals (`TotalsCalculator`, same as server) |
| `HistoryTimeline` | `EntityType`/`EntityId` audit history (check access to the record first) |
| `EmptyState`, `ErrorBanner`, `StatusBadge` | Empty lists, load errors with retry, status colours + text |
| `Toaster` (inject) | `Success("Purchase order approved")`, `Error(ex)` |
| `Fmt` | `Qty`, `Money`, `Price`, `Percent`, `Date`, `DateTime(utc, clock)` — all display formatting |
| `UrlState` | `Get/GetInt/GetDate/Set` query-string state; or `[SupplyParameterFromQuery]` |

Routes and nav entries already exist in `Services/NavCatalog.cs` (e.g. `/purchase-orders`, `/transfers`); build
pages at those routes. Add pages with `@page "/purchase-orders"` and
`@attribute [Authorize(Policy = Permissions.PurchaseOrdersView)]`.

### ConfirmDialog + Idempotency-Key

```csharp
var confirmed = await ConfirmDialog.ShowAsync(Dialogs, new ConfirmOptions("Reject purchase order",
    "The order goes back to Draft.", ConfirmText: "Reject", Destructive: true, RequireReason: true,
    OnConfirm: ctx => Service.RejectAsync(po.Id, ctx.Reason!, po.RowVersion, ctx.IdempotencyKey)));
if (confirmed is null) return;          // cancelled
Toaster.Success("Purchase order rejected");
await Reload();
```

`OnConfirm` runs inside the dialog: buttons are disabled while it runs, an error is shown in the dialog
(it stays open), and pressing Confirm again retries with the **same** Idempotency-Key — so a double click or a
retry replays instead of posting twice. The key is created once per dialog. Pass it into the service (pages call
services in-process; the API takes it from the header).

### Error display

- Load failures: `<ErrorBanner Error="_error" OnRetry="Load" />`.
- Action failures: `Toaster.Error(ex)` — `ErrorMessages.For(ex)` maps codes to the UI spec texts
  (`version_conflict` → "Someone else changed this record. Reload to see the latest version.", etc.).
- Field errors on forms: `ErrorMessages.FieldErrors(ex)` → show under the matching inputs.
- 409: offer reload (`ErrorBanner OnReload`).

### URL state

Filters, search, sort, page and page size live in the query string so back/forward and shared links work. Use
`FilterBar` + `SfDataGrid` (they do it) and `[SupplyParameterFromQuery]` for your own filter keys.

## 11. Integration tests

Use the shared fixture (real SQL Server; fresh `StockFlow_Test_{guid}` database built by the migrations and the
demo seed, dropped afterwards):

```csharp
[Collection(WebCollection.Name)]
public class PurchaseOrderApiTests(StockFlowWebFactory factory)
{
    [Fact]
    public async Task Viewer_cannot_approve()
    {
        var response = await factory.ClientFor(Users.Viewer).PostAsync("/api/v1/purchase-orders/1/approve", null);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Service_level_test()
    {
        await using var scope = await factory.ScopeForAsync(Users.Inventory);      // ICurrentUser = that user; operation scope
        var service = scope.ServiceProvider.GetRequiredService<IPurchaseOrderService>();
        var db = factory.Db(scope);                                                // StockFlowDbContext
    }
}
```

- `ClientFor(email)` sends `X-Test-User: email`; the test auth handler signs in as that seeded user (roles,
  permissions and warehouses come from the database). `ClientFor(null)` is anonymous and uses the real cookie path.
- Seeded users: `Users.Admin`, `Inventory`, `Warehouse` (MAIN), `Warehouse2` (NORTH), `Purchasing` (MAIN, NORTH),
  `Sales` (MAIN, SOUTH), `Viewer`; warehouses MAIN, NORTH, SOUTH.
- Connection: env `STOCKFLOW_TEST_SQL` (CI) or `localhost,14333` with `MSSQL_SA_PASSWORD` from `.env`.
- Tests share one database per run: create your own data with unique codes/SKUs (e.g. a GUID suffix); never
  rely on row counts of shared tables.
- Cover: permission granted vs forbidden, out-of-scope 404, each business-rule violation code, audit row written.

## 12. Rules

1. **No schema changes or migrations in feature branches.** If you need a column, index, constraint, entity or
   seed change, report it (what, why, which rule) in the PR description; the backbone owner adds it.
2. Do not edit `Program.cs`, `StockFlowDbContext`, configurations, `Components/Layout`, `Components/Shared` or
   `NavCatalog` in a feature branch; report needed changes. (Adding a new shared component in your own module
   folder is fine.)
3. Use the existing error codes only (`ErrorCodes`); no new codes without agreement.
4. All times are UTC in storage and DTOs; convert for display with `Fmt` + `IBusinessClock`.
5. Run `dotnet build`, `dotnet test` and `dotnet ef migrations has-pending-model-changes ...` before opening a PR,
   and tick the PR template checklist.
