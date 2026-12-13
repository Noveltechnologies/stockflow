# Roles and permissions (spec v1.1)

Access is checked on the server by permission, never by role name. Roles are bundles of permissions stored in `RolePermission`; a user may hold several roles and gets the union. The System Administrator runs the system but does not process stock documents.

## Warehouse scope
- System Administrator, Inventory Manager and Viewer act on all warehouses.
- Warehouse Manager, Purchase Manager and Sales Manager act only on warehouses listed in `UserWarehouseAccess`. With none assigned they see no documents or balances.
- Lists, reports, dashboard figures and API results are filtered by scope on the server. Out-of-scope record → 404 (not 403).
- Transfers check the source warehouse for create and dispatch, the destination for receive.

## Permission matrix
Yes = all warehouses; Scoped = assigned warehouses only; — = not granted.

| Permission | System Admin | Inventory Mgr | Warehouse Mgr | Purchase Mgr | Sales Mgr | Viewer |
|---|---|---|---|---|---|---|
| Users.Manage | Yes | — | — | — | — | — |
| Roles.Manage | Yes | — | — | — | — | — |
| Settings.Manage | Yes | — | — | — | — | — |
| AuditLog.View | Yes | Yes | — | — | — | — |
| MasterData.View | Yes | Yes | Yes | Yes | Yes | Yes |
| Products.Manage (incl. categories, units) | Yes | Yes | — | — | — | — |
| Warehouses.Manage | Yes | Yes | — | — | — | — |
| Suppliers.Manage | Yes | — | — | Yes | — | — |
| Customers.Manage | Yes | — | — | — | Yes | — |
| Import.Run | Yes | Yes | — | — | — | — |
| Inventory.View | Yes | Yes | Scoped | Scoped | Scoped | Yes |
| Inventory.OpeningStock | — | Yes | — | — | — | — |
| Adjustments.Create | — | Yes | Scoped | — | — | — |
| Adjustments.Approve | — | Yes | — | — | — | — |
| Transfers.Create | — | Yes | Scoped | — | — | — |
| Transfers.Approve | — | Yes | — | — | — | — |
| Transfers.Dispatch | — | Yes | Scoped | — | — | — |
| Transfers.Receive | — | Yes | Scoped | — | — | — |
| PurchaseOrders.View | Yes | Yes | Scoped | Scoped | — | Yes |
| PurchaseOrders.Create | — | — | — | Scoped | — | — |
| PurchaseOrders.Approve | Yes | Yes | — | — | — | — |
| GoodsReceipts.Post | — | Yes | Scoped | — | — | — |
| SalesOrders.View | Yes | Yes | Scoped | — | Scoped | Yes |
| SalesOrders.Create | — | — | — | — | Scoped | — |
| SalesOrders.Confirm | — | — | — | — | Scoped | — |
| SalesDispatches.Post | — | Yes | Scoped | — | — | — |
| Reversals.Post | — | Yes | — | — | — | — |
| Dashboard.View | Yes | Yes | Scoped | Scoped | Scoped | Yes |
| Reports.View and Reports.Export | Yes | Yes | Scoped | Scoped | Scoped | Yes |

## Rules on top of the matrix
- No self-approval (BR-GEN-05): approver of a PO, transfer, adjustment or transfer variance cannot be its creator, submitter or, for variances, its receiver.
- Purchase Managers can see stock (Inventory.View) to plan orders, but receiving is a warehouse task (D8).
- Role and permission changes, user activation and warehouse assignments are audited with before and after values.
- The permission catalogue is a set of constants in code; the seed migration creates the six roles with this matrix. Administrators can change role contents later, each change audited.
- UI spec S-44: the System Administrator role cannot lose Users.Manage or Roles.Manage.
