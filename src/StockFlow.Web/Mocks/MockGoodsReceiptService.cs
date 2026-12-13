using StockFlow.Application.Common;
using StockFlow.Web.Services;
using StockFlow.Application.Lookups;
using StockFlow.Application.Purchasing.Contracts;
using StockFlow.Application.Security;
using StockFlow.Application.Settings;
using StockFlow.Domain.Calculations;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Purchasing;
using StockFlow.Domain.Workflows;

namespace StockFlow.Web.Mocks;

/// <summary>In-memory <see cref="IGoodsReceiptService"/>: posting adds stock and recalculates the PO like the real posting service.</summary>
public sealed class MockGoodsReceiptService(OrdersMockStore store, ICurrentUser user, ISettingsService settings,
    IProductLookupService products, IPartnerLookupService partners)
    : MockServiceBase(store, user, settings, products, partners), IGoodsReceiptService
{
    private const string PostOperation = "goods-receipt.post";
    private const string ReverseOperation = "goods-receipt.reverse";

    public Task<PagedResult<GoodsReceiptListItemDto>> ListAsync(GoodsReceiptFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        Require(Permissions.PurchaseOrdersView);
        lock (Store.Gate)
        {
            var rows = Store.Receipts
                .Where(r => User.CanAccessWarehouse(r.WarehouseId))
                .Select(r => (Receipt: r, Po: Store.PurchaseOrders.FirstOrDefault(p => p.PurchaseOrderId == r.PurchaseOrderId)))
                .Where(x => x.Po is not null)
                .Where(x => filter.Status is null || x.Receipt.Status == filter.Status)
                .Where(x => filter.PurchaseOrderId is null || x.Receipt.PurchaseOrderId == filter.PurchaseOrderId)
                .Where(x => filter.SupplierId is null || x.Po!.SupplierId == filter.SupplierId)
                .Where(x => filter.WarehouseId is null || x.Receipt.WarehouseId == filter.WarehouseId)
                .Where(x => InRange(DateOnly.FromDateTime(x.Receipt.PostedAt ?? x.Receipt.CreatedAt), filter.From, filter.To))
                .Where(x => Matches(page.SearchTerm, x.Receipt.GrnNumber, x.Po!.PoNumber, x.Receipt.SupplierDeliveryNote))
                .Select(x => new GoodsReceiptListItemDto
                {
                    GoodsReceiptId = x.Receipt.GoodsReceiptId,
                    GrnNumber = x.Receipt.GrnNumber,
                    Status = x.Receipt.Status,
                    Date = x.Receipt.PostedAt ?? x.Receipt.CreatedAt,
                    PurchaseOrderId = x.Po!.PurchaseOrderId,
                    PoNumber = x.Po.PoNumber,
                    SupplierId = x.Po.SupplierId,
                    SupplierName = Store.SupplierInfo(x.Po.SupplierId).Name,
                    WarehouseId = x.Receipt.WarehouseId,
                    WarehouseName = Store.WarehouseName(x.Receipt.WarehouseId),
                    SupplierDeliveryNote = x.Receipt.SupplierDeliveryNote,
                    LineCount = x.Receipt.Items.Count,
                    TotalQuantity = x.Receipt.Items.Sum(i => i.QuantityReceived),
                    ReceivedByName = MockUsers.NameOf(x.Receipt.PostedBy ?? x.Receipt.CreatedBy),
                })
                .ToList();
            return Task.FromResult(Page(rows, page, r => r.OrderByDescending(x => x.Date)));
        }
    }

    public async Task<GoodsReceiptDto> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        Require(Permissions.PurchaseOrdersView);
        var s = await SettingsAsync(cancellationToken);
        lock (Store.Gate)
        {
            var r = Find(id);
            return ToDto(r, PoOf(r), s);
        }
    }

    public async Task<GoodsReceiptDto> GetNewAsync(int purchaseOrderId, CancellationToken cancellationToken = default)
    {
        Require(Permissions.GoodsReceiptsPost);
        var s = await SettingsAsync(cancellationToken);
        lock (Store.Gate)
        {
            var po = FindPo(purchaseOrderId);
            po.EnsureCanReceive();
            var template = new GoodsReceipt { PurchaseOrderId = po.PurchaseOrderId, WarehouseId = po.WarehouseId, CreatedAt = Store.UtcNow, CreatedBy = Me };
            return ToDto(template, po, s);
        }
    }

    public async Task<GoodsReceiptDto> CreateAsync(GoodsReceiptSaveRequest request, CancellationToken cancellationToken = default)
    {
        Require(Permissions.GoodsReceiptsPost);
        var s = await SettingsAsync(cancellationToken);
        lock (Store.Gate)
        {
            var po = FindPo(request.PurchaseOrderId);
            po.EnsureCanReceive();
            var receipt = new GoodsReceipt
            {
                GoodsReceiptId = Store.NextId(),
                GrnNumber = Store.NextNumber("GRN"),
                PurchaseOrderId = po.PurchaseOrderId,
                WarehouseId = po.WarehouseId,
                CreatedAt = Store.UtcNow,
                CreatedBy = Me,
            };
            Apply(receipt, po, request, s.ReceiptTolerancePercent);
            Store.Receipts.Add(receipt);
            Store.Touch(receipt);
            return ToDto(receipt, po, s);
        }
    }

    public async Task<GoodsReceiptDto> UpdateAsync(int id, GoodsReceiptSaveRequest request, CancellationToken cancellationToken = default)
    {
        Require(Permissions.GoodsReceiptsPost);
        var s = await SettingsAsync(cancellationToken);
        lock (Store.Gate)
        {
            var receipt = Find(id);
            CheckVersion(receipt, request.RowVersion);
            receipt.EnsureEditable();
            if (request.PurchaseOrderId != 0 && request.PurchaseOrderId != receipt.PurchaseOrderId)
                throw AppException.Validation("purchaseOrderId", "The purchase order of a receipt can't change.");
            var po = PoOf(receipt);
            po.EnsureCanReceive();
            Apply(receipt, po, request, s.ReceiptTolerancePercent);
            Store.Touch(receipt, Me);
            return ToDto(receipt, po, s);
        }
    }

    public Task DeleteAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        Require(Permissions.GoodsReceiptsPost);
        lock (Store.Gate)
        {
            var receipt = Find(id);
            CheckVersion(receipt, rowVersion);
            PostedDocumentWorkflow.GoodsReceipt.EnsureAllowed(receipt.Status, DocumentActions.Delete);
            Store.Receipts.Remove(receipt);
        }
        return Task.CompletedTask;
    }

    public async Task<GoodsReceiptDto> PostAsync(int id, byte[] rowVersion, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        Require(Permissions.GoodsReceiptsPost);
        var s = await SettingsAsync(cancellationToken);
        lock (Store.Gate)
        {
            var receipt = Find(id);
            var po = PoOf(receipt);
            if (IsReplay(idempotencyKey, PostOperation, id)) return ToDto(receipt, po, s);
            if (receipt.Status != PostedDocumentStatus.Draft) throw AppException.AlreadyPosted(receipt.GrnNumber);
            CheckVersion(receipt, rowVersion);
            po.EnsureCanReceive();
            CheckQuantities(receipt.Items.Select(i => (i.PurchaseOrderItemId, i.QuantityReceived)).ToList(), po, s.ReceiptTolerancePercent);
            var me = Me;
            receipt.MarkPosted(me, Store.UtcNow);
            foreach (var item in receipt.Items) Store.AddStock(item.ProductId, receipt.WarehouseId, item.QuantityReceived);
            OrdersMockStore.ApplyReceipt(po, receipt, +1);
            Store.ReceiptPostings[receipt.GoodsReceiptId] = 90000 + receipt.GoodsReceiptId;
            Store.Touch(receipt, me);
            Store.Touch(po, me);
            RememberKey(idempotencyKey, PostOperation, id);
            return ToDto(receipt, po, s);
        }
    }

    public async Task<GoodsReceiptDto> ReverseAsync(int id, string reason, byte[] rowVersion, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        Require(Permissions.ReversalsPost);
        var s = await SettingsAsync(cancellationToken);
        lock (Store.Gate)
        {
            var receipt = Find(id);
            var po = PoOf(receipt);
            if (IsReplay(idempotencyKey, ReverseOperation, id)) return ToDto(receipt, po, s);
            CheckVersion(receipt, rowVersion);
            PostedDocumentWorkflow.GoodsReceipt.EnsureAllowed(receipt.Status, DocumentActions.Reverse);
            po.EnsureCanReverseReceipt();
            // BR-INV-04: the stock must still be there to take back out.
            var shortLines = receipt.Items
                .Where(i => Store.Available(i.ProductId, receipt.WarehouseId) < i.QuantityReceived)
                .Select(i => new InsufficientStockLine(i.ProductId, Store.ProductInfo(i.ProductId).Sku, receipt.WarehouseId,
                    Store.WarehouseName(receipt.WarehouseId), Store.Available(i.ProductId, receipt.WarehouseId), i.QuantityReceived, i.GoodsReceiptItemId))
                .ToList();
            if (shortLines.Count > 0) throw AppException.InsufficientStock(shortLines);
            var me = Me;
            receipt.MarkReversed(me, Store.UtcNow, reason);
            foreach (var item in receipt.Items) Store.AddStock(item.ProductId, receipt.WarehouseId, -item.QuantityReceived);
            OrdersMockStore.ApplyReceipt(po, receipt, -1);
            Store.Touch(receipt, me);
            Store.Touch(po, me);
            RememberKey(idempotencyKey, ReverseOperation, id);
            return ToDto(receipt, po, s);
        }
    }

    public async Task<byte[]> GetPdfAsync(int id, CancellationToken cancellationToken = default)
    {
        var dto = await GetAsync(id, cancellationToken);
        var lines = new List<string>
        {
            $"Purchase order: {dto.PoNumber}",
            $"Supplier: {dto.SupplierName}",
            $"Received at: {dto.WarehouseName}",
            $"Supplier delivery note: {dto.SupplierDeliveryNote ?? "-"}",
            $"Status: {EnumDisplay.Label(dto.Status)}   Posted by: {dto.PostedByName ?? "-"}",
            "",
            "SKU         Product                              Quantity   Unit",
        };
        lines.AddRange(dto.Lines.Where(l => l.QuantityReceived > 0).Select(l => $"{l.Sku,-10}  {l.ProductName,-34}  {Fmt.Qty(l.QuantityReceived),9}   {l.UnitCode}"));
        if (dto.Notes is not null) lines.AddRange(["", $"Notes: {dto.Notes}"]);
        return MockPdf.Build($"Goods receipt note {dto.GrnNumber}", lines);
    }

    // ---------- helpers ----------

    private GoodsReceipt Find(int id)
    {
        var r = Store.Receipts.FirstOrDefault(x => x.GoodsReceiptId == id) ?? throw AppException.NotFound();
        RequireScope(r.WarehouseId);
        return r;
    }

    private PurchaseOrder FindPo(int id)
    {
        var po = Store.PurchaseOrders.FirstOrDefault(p => p.PurchaseOrderId == id) ?? throw AppException.NotFound();
        RequireScope(po.WarehouseId);
        return po;
    }

    private PurchaseOrder PoOf(GoodsReceipt r) => Store.PurchaseOrders.First(p => p.PurchaseOrderId == r.PurchaseOrderId);

    private void Apply(GoodsReceipt receipt, PurchaseOrder po, GoodsReceiptSaveRequest r, decimal tolerance)
    {
        var errors = new List<FieldError>();
        MaxLength(errors, "supplierDeliveryNote", r.SupplierDeliveryNote, 50);
        MaxLength(errors, "notes", r.Notes, 1000);
        var lines = r.Lines.Where(l => l.Quantity != 0).ToList();
        if (lines.Count == 0) errors.Add(new(ErrorCodes.ValidationFailed, "lines", "Enter a quantity above 0 on at least one line."));
        foreach (var l in lines)
        {
            var item = po.Items.FirstOrDefault(i => i.PurchaseOrderItemId == l.PurchaseOrderLineId);
            if (item is null)
            {
                errors.Add(new(ErrorCodes.ValidationFailed, $"lines[{l.PurchaseOrderLineId}].quantity", "This line is not on the purchase order."));
                continue;
            }
            ValidateQuantity(errors, $"lines[{l.PurchaseOrderLineId}].quantity", l.Quantity, Store.ProductInfo(item.ProductId).AllowsDecimal);
        }
        ThrowIfAny(errors);
        CheckQuantities(lines.Select(l => (l.PurchaseOrderLineId, l.Quantity)).ToList(), po, tolerance);

        receipt.SupplierDeliveryNote = Clean(r.SupplierDeliveryNote);
        receipt.Notes = Clean(r.Notes);
        receipt.Items = lines.Select(l =>
        {
            var item = po.Items.First(i => i.PurchaseOrderItemId == l.PurchaseOrderLineId);
            return new GoodsReceiptItem
            {
                GoodsReceiptItemId = Store.NextId(), GoodsReceiptId = receipt.GoodsReceiptId, PurchaseOrderItemId = item.PurchaseOrderItemId,
                ProductId = item.ProductId, QuantityReceived = l.Quantity, UnitCost = item.NetUnitPrice,
            };
        }).ToList();
    }

    /// <summary>BR-PUR-07: cumulative received ≤ ordered × (1 + tolerance %) → 422 over_receipt on the first line over.</summary>
    private static void CheckQuantities(IReadOnlyList<(int PoLineId, decimal Quantity)> lines, PurchaseOrder po, decimal tolerance)
    {
        foreach (var (lineId, qty) in lines)
        {
            var item = po.Items.First(i => i.PurchaseOrderItemId == lineId);
            if (qty > MockPurchaseOrderService.MaxReceivable(item, tolerance))
                throw AppException.OverReceipt(qty, item.QuantityOrdered, tolerance, $"lines[{lineId}].quantity");
        }
    }

    private GoodsReceiptDto ToDto(GoodsReceipt r, PurchaseOrder po, CompanySettingDto s)
    {
        var supplier = Store.SupplierInfo(po.SupplierId);
        var tolerance = s.ReceiptTolerancePercent;
        // Lines: every PO line still open plus the lines on this receipt (posted receipts show only their own lines).
        var mine = r.Items.ToDictionary(i => i.PurchaseOrderItemId);
        var poLines = po.Items.OrderBy(i => i.LineNumber)
            .Where(i => mine.ContainsKey(i.PurchaseOrderItemId) || (r.Status == PostedDocumentStatus.Draft && MockPurchaseOrderService.MaxReceivable(i, tolerance) > 0));
        var lines = poLines.Select(i =>
        {
            mine.TryGetValue(i.PurchaseOrderItemId, out var gi);
            var prod = Store.ProductInfo(i.ProductId);
            var before = r.Status == PostedDocumentStatus.Posted && gi is not null ? i.QuantityReceived - gi.QuantityReceived : i.QuantityReceived;
            var qty = gi?.QuantityReceived ?? 0;
            var unitCost = gi?.UnitCost ?? i.NetUnitPrice;
            return new GoodsReceiptLineDto
            {
                GoodsReceiptLineId = gi?.GoodsReceiptItemId ?? 0,
                PurchaseOrderLineId = i.PurchaseOrderItemId,
                ProductId = i.ProductId,
                Sku = prod.Sku,
                ProductName = prod.Name,
                UnitCode = prod.Unit,
                AllowsDecimal = prod.AllowsDecimal,
                QuantityOrdered = i.QuantityOrdered,
                QuantityReceivedBefore = before,
                QuantityOutstanding = Math.Max(0, i.QuantityOrdered - before),
                MaxReceivableQuantity = Math.Max(0, Math.Round(i.QuantityOrdered * (1 + tolerance / 100m), 4, MidpointRounding.ToZero) - before),
                QuantityReceived = qty,
                UnitCost = unitCost,
                LineValue = TotalsCalculator.RoundAmount(qty * unitCost),
            };
        }).ToList();

        var actions = AllowedActions.For(PostedDocumentWorkflow.GoodsReceipt, r.Status, User, User.CanAccessWarehouse(r.WarehouseId))
            .Add(DocumentActions.Edit, Permissions.GoodsReceiptsPost, () => r.GoodsReceiptId != 0)
            .Add(DocumentActions.Post, Permissions.GoodsReceiptsPost, () => r.GoodsReceiptId != 0 && PurchaseOrderWorkflow.Instance.IsAllowed(po.Status, DocumentActions.CreateReceipt))
            .Add(DocumentActions.Reverse, Permissions.ReversalsPost, () => PurchaseOrderWorkflow.Instance.IsAllowed(po.Status, DocumentActions.Reverse))
            .Add(DocumentActions.Delete, Permissions.GoodsReceiptsPost, () => r.GoodsReceiptId != 0)
            .AddExtra(OrderDocumentActions.Print, Permissions.PurchaseOrdersView, () => r.Status != PostedDocumentStatus.Draft)
            .Build();

        return new GoodsReceiptDto
        {
            GoodsReceiptId = r.GoodsReceiptId,
            GrnNumber = r.GrnNumber,
            Status = r.Status,
            PurchaseOrderId = po.PurchaseOrderId,
            PoNumber = po.PoNumber,
            PurchaseOrderStatus = po.Status,
            SupplierId = po.SupplierId,
            SupplierName = supplier.Name,
            WarehouseId = r.WarehouseId,
            WarehouseName = Store.WarehouseName(r.WarehouseId),
            SupplierDeliveryNote = r.SupplierDeliveryNote,
            Notes = r.Notes,
            ReceiptTolerancePercent = tolerance,
            CurrencyCode = s.CurrencyCode,
            CreatedAt = r.CreatedAt,
            CreatedByName = MockUsers.NameOf(r.CreatedBy),
            PostedAt = r.PostedAt,
            PostedByName = r.PostedBy is null ? null : MockUsers.NameOf(r.PostedBy),
            ReversedAt = r.ReversedAt,
            ReversedByName = r.ReversedBy is null ? null : MockUsers.NameOf(r.ReversedBy),
            ReverseReason = r.ReverseReason,
            StockPostingId = Store.ReceiptPostings.TryGetValue(r.GoodsReceiptId, out var posting) ? posting : null,
            Lines = lines,
            TotalQuantity = lines.Sum(l => l.QuantityReceived),
            TotalValue = lines.Sum(l => l.LineValue),
            AllowedActions = actions,
            RowVersion = r.RowVersion,
        };
    }
}
