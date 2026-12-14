# Data model
The database has 30 tables in 7 schemas. The ledger (`StockTransaction`) is the source of truth for stock; balances are a projection of it kept in step by the posting service.

## Entity map

[diagram: Entity map · 30 tables, 7 schemas]
Goods receipts, dispatches, adjustments and transfers each create one `StockPosting`, which writes the ledger rows and updates `InventoryBalance` in the same transaction. Every document line references a product, and every document a warehouse; those links are omitted from the picture for clarity.

## Conventions

- Schemas follow the modules: `identity`, `setup`, `catalog`, `inventory`, `purchasing`, `sales`, `audit`. Table names are singular and match the entity.

- Keys: `int` identity for master data and documents; `bigint` identity for `StockTransaction`, `StockPosting` and `AuditLog`; `uniqueidentifier` for Identity users and roles.

- Standard columns on every table, not repeated below: `CreatedAt datetime2(3)`, `CreatedBy uniqueidentifier`, `ModifiedAt datetime2(3) NULL`, `ModifiedBy uniqueidentifier NULL`. Ledger and audit tables have only the Created pair.

- Row version: `RowVersion rowversion` on every editable table (marked RV below).

- Types: quantities `decimal(18,4)`; prices and unit costs `decimal(18,4)`; amounts `decimal(18,2)`; percentages `decimal(5,2)`; enumerations `tinyint` with a check constraint; text `nvarchar` with the stated length.

- Deactivation: master data has `IsActive bit NOT NULL DEFAULT 1`. Nothing referenced by a transaction is deleted.

- Foreign keys: no cascading deletes, except header-to-line on draft documents.

## Enumerations

|Enumeration
 |Values (stored number: name)
 |
|TransactionType
 |1 Opening Stock, 2 Purchase Receipt, 3 Sales Dispatch, 4 Adjustment Increase, 5 Adjustment Decrease, 6 Transfer Out, 7 Transfer In, 8 Customer Return (reserved), 9 Supplier Return (reserved)
 |
|PostingSourceType
 |1 Goods Receipt, 2 Sales Dispatch, 3 Stock Adjustment, 4 Transfer Dispatch, 5 Transfer Receipt
 |
|PurchaseOrderStatus
 |1 Draft, 2 Submitted, 3 Approved, 4 Partially Received, 5 Fully Received, 6 Closed, 7 Cancelled
 |
|SalesOrderStatus
 |1 Draft, 2 Confirmed, 3 Partially Dispatched, 4 Fully Dispatched, 5 Closed, 6 Cancelled
 |
|TransferStatus
 |1 Draft, 2 Submitted, 3 Approved, 4 In Transit, 5 Variance Review, 6 Received, 7 Cancelled
 |
|AdjustmentStatus
 |1 Draft, 2 Submitted, 3 Posted, 4 Reversed, 5 Cancelled
 |
|PostedDocumentStatus (receipt, dispatch)
 |1 Draft, 2 Posted, 3 Reversed
 |
|AdjustmentReason
 |1 Opening Stock, 2 Count Correction, 3 Damaged, 4 Expired, 5 Lost or Stolen, 6 Found, 7 Customer Return, 8 Supplier Return, 9 Other
 |
|AdjustmentLineMode
 |1 Counted, 2 Change
 |
|DocumentType (numbering)
 |PO, SO, GRN, DSP, TRF, ADJ
 |A reversal keeps the original transaction type, negates the quantity and sets `ReversesTransactionId`.

## Column-level schema
Standard columns and row versions follow the conventions above. PK = primary key, FK = foreign key, UQ = unique.

### identity and setup
identity.ApplicationUser (extends ASP.NET Core Identity user; Identity's own columns such as PasswordHash, SecurityStamp, LockoutEnd, AccessFailedCount and TwoFactorEnabled are kept as generated)

|Column
 |Type
 |Null
 |Rules
 |
|Id
 |uniqueidentifier
 |No
 |PK
 |
|UserName
 |nvarchar(256)
 |No
 |UQ
 |
|Email
 |nvarchar(256)
 |No
 |UQ
 |
|FullName
 |nvarchar(150)
 |No
 | |
|IsActive
 |bit
 |No
 |Default 1; inactive users cannot sign in
 |
|LastSignInAt
 |datetime2(3)
 |Yes
 | |identity.ApplicationRole: Id uniqueidentifier PK; Name nvarchar(256) UQ; Description nvarchar(500) NULL. Six seeded roles.
identity.UserRole (Identity's user-role link): UserId FK, RoleId FK; PK (UserId, RoleId).
identity.RolePermission: RoleId FK; Permission varchar(100) (a name from the permission catalogue); PK (RoleId, Permission).
identity.UserWarehouseAccess: UserId FK; WarehouseId FK; PK (UserId, WarehouseId).
setup.CompanySetting (exactly one row, `Id = 1`; RV)

|Column
 |Type
 |Null
 |Rules
 |
|Id
 |tinyint
 |No
 |PK, check = 1
 |
|CompanyName
 |nvarchar(200)
 |No
 | |
|CurrencyCode
 |char(3)
 |No
 |ISO 4217; locked after first posting
 |
|BusinessTimeZone
 |varchar(64)
 |No
 |IANA name; locked after first posting
 |
|PoApprovalThreshold
 |decimal(18,2)
 |No
 |Default 5000
 |
|AdjustmentApprovalThreshold
 |decimal(18,2)
 |No
 |Default 1000 (increase value)
 |
|ReceiptTolerancePercent
 |decimal(5,2)
 |No
 |Default 0, range 0–50
 |
|DefaultTaxRatePercent
 |decimal(5,2)
 |No
 |Default 0
 |
|LowStockDigestEnabled
 |bit
 |No
 |Default 0
 |
|LowStockDigestTime
 |time(0)
 |No
 |Default 07:00 business time
 |
|LowStockDigestRecipients
 |nvarchar(1000)
 |Yes
 |Semicolon-separated emails
 |setup.DocumentSequence (RV): DocumentType char(3); Year smallint; NextNumber int, default 1; PK (DocumentType, Year). Incremented inside the saving transaction.
setup.IdempotencyRecord: IdempotencyKey uniqueidentifier PK; UserId uniqueidentifier; Endpoint varchar(200); RequestHash char(64) (SHA-256 of body); StatusCode smallint; ResponseBody nvarchar(max); CreatedAt datetime2(3). Kept 7 days. Same key with a different hash → 422.

### catalog
catalog.Category (RV): CategoryId int PK; Name nvarchar(100); ParentCategoryId int NULL FK self; IsActive. UQ (ParentCategoryId, Name). Depth ≤ 2 enforced in the domain.
catalog.UnitOfMeasure (RV): UnitOfMeasureId int PK; Code nvarchar(10) UQ (e.g. PCS, KG); Name nvarchar(50); AllowsDecimal bit default 0; IsActive.
catalog.Product (RV)

|Column
 |Type
 |Null
 |Rules
 |
|ProductId
 |int
 |No
 |PK
 |
|Sku
 |nvarchar(50)
 |No
 |UQ; upper-case; locked once HasTransactions = 1
 |
|Name
 |nvarchar(200)
 |No
 |Indexed
 |
|Description
 |nvarchar(2000)
 |Yes
 | |
|CategoryId
 |int
 |No
 |FK Category
 |
|UnitOfMeasureId
 |int
 |No
 |FK UnitOfMeasure; locked once HasTransactions = 1
 |
|Barcode
 |nvarchar(50)
 |Yes
 |UQ where not null
 |
|MinimumStock
 |decimal(18,4)
 |No
 |Default 0, ≥ 0
 |
|DefaultPurchasePrice
 |decimal(18,4)
 |Yes
 |Prefills PO lines
 |
|DefaultSalesPrice
 |decimal(18,4)
 |Yes
 |Prefills SO lines
 |
|AverageCost
 |decimal(18,4)
 |No
 |Default 0; written only by posting
 |
|HasTransactions
 |bit
 |No
 |Default 0; set by first posting
 |
|IsActive
 |bit
 |No
 |Default 1
 |catalog.Warehouse (RV): WarehouseId int PK; Code nvarchar(20) UQ; Name nvarchar(100); AddressLine1 nvarchar(200); AddressLine2 nvarchar(200) NULL; City nvarchar(100); Region nvarchar(100) NULL; PostalCode nvarchar(20) NULL; Country nvarchar(100); ContactPerson nvarchar(100) NULL; Phone nvarchar(30) NULL; Email nvarchar(256) NULL; IsActive.
catalog.Supplier (RV): SupplierId int PK; Code nvarchar(20) UQ; Name nvarchar(200); ContactPerson, Phone, Email as Warehouse; the same six address columns; TaxIdentifier nvarchar(50) NULL; IsActive.
catalog.Customer (RV): CustomerId int PK; Code nvarchar(20) UQ; Name nvarchar(200); ContactPerson, Phone, Email; Billing address (six columns prefixed `Billing`); Shipping address (six columns prefixed `Shipping`); IsActive.

### inventory
inventory.InventoryBalance (RV)

|Column
 |Type
 |Null
 |Rules
 |
|InventoryBalanceId
 |int
 |No
 |PK
 |
|ProductId
 |int
 |No
 |FK Product
 |
|WarehouseId
 |int
 |No
 |FK Warehouse; UQ (ProductId, WarehouseId)
 |
|QuantityOnHand
 |decimal(18,4)
 |No
 |Default 0; check ≥ 0
 |
|QuantityReserved
 |decimal(18,4)
 |No
 |Default 0; check ≥ 0 and ≤ QuantityOnHand
 |
|LastTransactionId
 |bigint
 |Yes
 |Last ledger row applied
 |
|LastUpdatedAt
 |datetime2(3)
 |No
 | |inventory.StockPosting (insert-only)

|Column
 |Type
 |Null
 |Rules
 |
|StockPostingId
 |bigint
 |No
 |PK
 |
|SourceType
 |tinyint
 |No
 |PostingSourceType
 |
|SourceId
 |int
 |No
 |Id of the receipt, dispatch, adjustment or transfer
 |
|IsReversal
 |bit
 |No
 |UQ (SourceType, SourceId, IsReversal)
 |
|ReversesPostingId
 |bigint
 |Yes
 |FK self; UQ where not null
 |
|IdempotencyKey
 |uniqueidentifier
 |No
 |UQ
 |
|PostedAt
 |datetime2(3)
 |No
 | |
|PostedBy
 |uniqueidentifier
 |No
 | |inventory.StockTransaction (the ledger; insert-only)

|Column
 |Type
 |Null
 |Rules
 |
|StockTransactionId
 |bigint
 |No
 |PK
 |
|StockPostingId
 |bigint
 |No
 |FK StockPosting
 |
|ProductId
 |int
 |No
 |FK Product
 |
|WarehouseId
 |int
 |No
 |FK Warehouse
 |
|TransactionType
 |tinyint
 |No
 |TransactionType
 |
|Quantity
 |decimal(18,4)
 |No
 |Signed: + in, − out; check ≠ 0
 |
|UnitCost
 |decimal(18,4)
 |No
 |Per BR-COST rules
 |
|BalanceAfter
 |decimal(18,4)
 |No
 |On hand for product and warehouse after this row
 |
|SourceType
 |tinyint
 |No
 |Same as its posting
 |
|SourceId
 |int
 |No
 |Document id
 |
|SourceLineId
 |int
 |No
 |Document line id
 |
|ReversesTransactionId
 |bigint
 |Yes
 |FK self; UQ where not null
 |
|TransactionDate
 |datetime2(3)
 |No
 |Posting time, UTC
 |inventory.StockAdjustment (RV): StockAdjustmentId int PK; AdjustmentNumber varchar(20) UQ; WarehouseId FK; Reason tinyint; Notes nvarchar(1000) NULL (required when Reason = Other); Status tinyint; SubmittedAt, SubmittedBy, ApprovedAt, ApprovedBy, PostedAt NULL; RejectedReason nvarchar(500) NULL; CancelledAt, CancelledBy NULL; ReversedAt, ReversedBy NULL; ReverseReason nvarchar(500) NULL.
inventory.StockAdjustmentItem: StockAdjustmentItemId int PK; StockAdjustmentId FK; ProductId FK; Mode tinyint (Counted or Change); CountedQuantity decimal(18,4) NULL (≥ 0, required in Counted mode); QuantityChange decimal(18,4) NULL (≠ 0, required in Change mode); OnHandAtSubmit decimal(18,4) NULL; PostedQuantityChange decimal(18,4) NULL (set at posting); UnitCost decimal(18,4) NULL. UQ (StockAdjustmentId, ProductId).
inventory.StockTransfer (RV): StockTransferId int PK; TransferNumber varchar(20) UQ; SourceWarehouseId FK; DestinationWarehouseId FK, check ≠ source; Status tinyint; Notes nvarchar(1000) NULL; SubmittedAt/By, ApprovedAt/By, DispatchedAt/By, ReceivedAt/By, VarianceAcknowledgedAt/By, CancelledAt/By (all NULL); RejectedReason, CancelReason nvarchar(500) NULL.
inventory.StockTransferItem: StockTransferItemId int PK; StockTransferId FK; ProductId FK; QuantityRequested decimal(18,4) > 0; QuantityDispatched decimal(18,4) default 0; QuantityReceived decimal(18,4) default 0; UnitCost decimal(18,4) NULL (set at dispatch); VarianceReason nvarchar(500) NULL. Check QuantityReceived ≤ QuantityDispatched ≤ QuantityRequested. UQ (StockTransferId, ProductId).

### purchasing
purchasing.PurchaseOrder (RV)

|Column
 |Type
 |Null
 |Rules
 |
|PurchaseOrderId
 |int
 |No
 |PK
 |
|PoNumber
 |varchar(20)
 |No
 |UQ
 |
|SupplierId
 |int
 |No
 |FK Supplier
 |
|WarehouseId
 |int
 |No
 |FK Warehouse
 |
|Status
 |tinyint
 |No
 |PurchaseOrderStatus
 |
|OrderDate
 |date
 |No
 |Business date
 |
|ExpectedDate
 |date
 |Yes
 |≥ OrderDate
 |
|SupplierReference
 |nvarchar(50)
 |Yes
 |Supplier quote or order ref
 |
|SubTotal, DiscountTotal, TaxTotal, GrandTotal
 |decimal(18,2)
 |No
 |Recalculated on every line change
 |
|Notes
 |nvarchar(1000)
 |Yes
 | |
|SubmittedAt/By, ApprovedAt/By
 |datetime2(3) / uniqueidentifier
 |Yes
 | |
|IsAutoApproved
 |bit
 |No
 |Default 0
 |
|RejectedReason, CloseReason, CancelReason
 |nvarchar(500)
 |Yes
 | |
|ClosedAt/By, CancelledAt/By
 |datetime2(3) / uniqueidentifier
 |Yes
 | |purchasing.PurchaseOrderItem: PurchaseOrderItemId int PK; PurchaseOrderId FK; LineNumber smallint; ProductId FK; QuantityOrdered decimal(18,4) > 0; QuantityReceived decimal(18,4) default 0; UnitPrice decimal(18,4) ≥ 0; DiscountPercent, TaxRatePercent decimal(5,2) 0–100; GrossAmount, DiscountAmount, TaxAmount, LineTotal decimal(18,2). UQ (PurchaseOrderId, ProductId) and (PurchaseOrderId, LineNumber).
purchasing.GoodsReceipt (RV): GoodsReceiptId int PK; GrnNumber varchar(20) UQ; PurchaseOrderId FK; WarehouseId FK (equals the PO's); Status tinyint; SupplierDeliveryNote nvarchar(50) NULL; Notes nvarchar(1000) NULL; PostedAt/By, ReversedAt/By NULL; ReverseReason nvarchar(500) NULL.
purchasing.GoodsReceiptItem: GoodsReceiptItemId int PK; GoodsReceiptId FK; PurchaseOrderItemId FK; ProductId FK; QuantityReceived decimal(18,4) > 0; UnitCost decimal(18,4) (net PO price, BR-COST-03). UQ (GoodsReceiptId, PurchaseOrderItemId).

### sales
sales.SalesOrder (RV): SalesOrderId int PK; SoNumber varchar(20) UQ; CustomerId FK; WarehouseId FK; Status tinyint; OrderDate date; RequestedDate date NULL; CustomerReference nvarchar(50) NULL; shipping address snapshot (six columns prefixed `Ship`); SubTotal, DiscountTotal, TaxTotal, GrandTotal decimal(18,2); Notes nvarchar(1000) NULL; ConfirmedAt/By, ClosedAt/By, CancelledAt/By NULL; CloseReason, CancelReason nvarchar(500) NULL.
sales.SalesOrderItem: SalesOrderItemId int PK; SalesOrderId FK; LineNumber smallint; ProductId FK; QuantityOrdered decimal(18,4) > 0; QuantityReserved decimal(18,4) default 0; QuantityDispatched decimal(18,4) default 0; UnitPrice decimal(18,4) ≥ 0; DiscountPercent, TaxRatePercent decimal(5,2); GrossAmount, DiscountAmount, TaxAmount, LineTotal decimal(18,2). Check QuantityReserved + QuantityDispatched ≤ QuantityOrdered. UQ (SalesOrderId, ProductId) and (SalesOrderId, LineNumber).
sales.SalesDispatch (RV): SalesDispatchId int PK; DispatchNumber varchar(20) UQ; SalesOrderId FK; WarehouseId FK (equals the SO's); Status tinyint; CarrierReference nvarchar(100) NULL; Notes nvarchar(1000) NULL; PostedAt/By, ReversedAt/By NULL; ReverseReason nvarchar(500) NULL.
sales.SalesDispatchItem: SalesDispatchItemId int PK; SalesDispatchId FK; SalesOrderItemId FK; ProductId FK; QuantityDispatched decimal(18,4) > 0; UnitCost decimal(18,4) (average at posting). UQ (SalesDispatchId, SalesOrderItemId).

### audit
audit.AuditLog (insert-only)

|Column
 |Type
 |Null
 |Rules
 |
|AuditLogId
 |bigint
 |No
 |PK
 |
|OccurredAt
 |datetime2(3)
 |No
 |Indexed
 |
|UserId
 |uniqueidentifier
 |Yes
 |Null for failed sign-in of unknown user
 |
|UserName
 |nvarchar(256)
 |No
 |Snapshot
 |
|Action
 |varchar(40)
 |No
 |e.g. Create, Update, Deactivate, Submit, Approve, Reject, Post, Reverse, Cancel, Close, SignIn, SignInFailed, PasswordReset, RoleChange, SettingChange
 |
|EntityType
 |varchar(100)
 |No
 | |
|EntityId
 |varchar(50)
 |No
 |Indexed with EntityType
 |
|Summary
 |nvarchar(500)
 |No
 |Human-readable line
 |
|ChangesJson
 |nvarchar(max)
 |Yes
 |Before and after values of changed fields
 |
|IpAddress
 |varchar(45)
 |Yes
 | |
|CorrelationId
 |varchar(64)
 |No
 |Request trace id
 |Total: 30 tables across 7 schemas.

## Constraints, indexes and concurrency

### Indexes beyond keys and unique constraints

|Table
 |Index
 |Serves
 |
|StockTransaction
 |(ProductId, WarehouseId, TransactionDate) include Quantity, UnitCost
 |Movement report, period opening and closing
 |
|StockTransaction
 |(TransactionDate) include ProductId, WarehouseId, TransactionType, Quantity
 |Date-range reports, dashboard recent movements
 |
|StockTransaction
 |(SourceType, SourceId)
 |Document drill-down, reversals
 |
|InventoryBalance
 |(WarehouseId) include QuantityOnHand, QuantityReserved
 |Stock by warehouse, low stock
 |
|Product
 |(Name), (CategoryId), (IsActive)
 |Search and filters
 |
|PurchaseOrder
 |(Status, WarehouseId), (SupplierId, OrderDate)
 |Work queues, supplier history
 |
|SalesOrder
 |(Status, WarehouseId), (CustomerId, OrderDate)
 |Work queues, customer history
 |
|StockTransfer
 |(Status, SourceWarehouseId), (Status, DestinationWarehouseId)
 |Outgoing and incoming queues, in-transit report
 |
|StockAdjustment
 |(Status, WarehouseId)
 |Approval queue
 |
|AuditLog
 |(OccurredAt), (EntityType, EntityId), (UserId, OccurredAt)
 |Audit viewer
 |
### Database-level protections

- Check constraints for every rule marked \"check\" in the tables above, so a bug in the application cannot store negative stock or over-reservation.

- The application's SQL login is denied UPDATE and DELETE on `StockTransaction`, `StockPosting` and `AuditLog` (set in a migration script).

- Read Committed Snapshot Isolation is switched on for the database so reports do not block postings.

### Posting algorithm
The posting service runs these steps in one database transaction:

- Check the `IdempotencyRecord`; if the key exists with the same request hash, return the stored response.

- Load the source document with its row version; verify its status allows the action and the user's permission and warehouse scope.

- Insert `StockPosting`. A unique-key violation on (SourceType, SourceId, IsReversal) means it was already posted: roll back and return 409.

- Sort lines by (ProductId, WarehouseId) so concurrent postings take locks in the same order and cannot deadlock.

- For each line, apply the balance change with one conditional statement, for example `UPDATE InventoryBalance SET QuantityOnHand += @q ... WHERE ProductId = @p AND WarehouseId = @w AND QuantityOnHand - QuantityReserved + @q >= 0`. Zero rows affected means insufficient stock: roll back and return 422 `insufficient_stock` naming the line.

- For inbound cost postings, lock the product row (`UPDLOCK`), compute the new average cost and update it.

- Insert the `StockTransaction` rows with unit cost and balance after.

- Update document lines (received, dispatched or reserved quantities), the document status and its row version.

- Write the `AuditLog` entry and the `IdempotencyRecord`, then commit.
Any exception rolls back everything. A deadlock or timeout is retried up to three times with the same idempotency key before returning 503.
