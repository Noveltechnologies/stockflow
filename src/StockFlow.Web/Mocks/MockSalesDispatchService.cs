using StockFlow.Application.Common;
using StockFlow.Web.Services;
using StockFlow.Application.Lookups;
using StockFlow.Application.Purchasing.Contracts;
using StockFlow.Application.Sales.Contracts;
using StockFlow.Application.Security;
using StockFlow.Application.Settings;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Sales;
using StockFlow.Domain.Workflows;

namespace StockFlow.Web.Mocks;

/// <summary>In-memory <see cref="ISalesDispatchService"/>: posting lowers on hand and the reservation; reversing restores both.</summary>
public sealed class MockSalesDispatchService(OrdersMockStore store, ICurrentUser user, ISettingsService settings,
    IProductLookupService products, IPartnerLookupService partners)
    : MockServiceBase(store, user, settings, products, partners), ISalesDispatchService
{
    private const string PostOperation = "dispatch.post";
    private const string ReverseOperation = "dispatch.reverse";

    public Task<PagedResult<SalesDispatchListItemDto>> ListAsync(SalesDispatchFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        Require(Permissions.SalesOrdersView);
        lock (Store.Gate)
        {
            var rows = Store.Dispatches
                .Where(d => User.CanAccessWarehouse(d.WarehouseId))
                .Select(d => (Dispatch: d, So: Store.SalesOrders.FirstOrDefault(s => s.SalesOrderId == d.SalesOrderId)))
                .Where(x => x.So is not null)
                .Where(x => filter.Status is null || x.Dispatch.Status == filter.Status)
                .Where(x => filter.SalesOrderId is null || x.Dispatch.SalesOrderId == filter.SalesOrderId)
                .Where(x => filter.CustomerId is null || x.So!.CustomerId == filter.CustomerId)
                .Where(x => filter.WarehouseId is null || x.Dispatch.WarehouseId == filter.WarehouseId)
                .Where(x => InRange(DateOnly.FromDateTime(x.Dispatch.PostedAt ?? x.Dispatch.CreatedAt), filter.From, filter.To))
                .Where(x => Matches(page.SearchTerm, x.Dispatch.DispatchNumber, x.So!.SoNumber, x.Dispatch.CarrierReference))
                .Select(x => new SalesDispatchListItemDto
                {
                    SalesDispatchId = x.Dispatch.SalesDispatchId,
                    DispatchNumber = x.Dispatch.DispatchNumber,
                    Status = x.Dispatch.Status,
                    Date = x.Dispatch.PostedAt ?? x.Dispatch.CreatedAt,
                    SalesOrderId = x.So!.SalesOrderId,
                    SoNumber = x.So.SoNumber,
                    CustomerId = x.So.CustomerId,
                    CustomerName = Store.CustomerInfo(x.So.CustomerId).Name,
                    WarehouseId = x.Dispatch.WarehouseId,
                    WarehouseName = Store.WarehouseName(x.Dispatch.WarehouseId),
                    CarrierReference = x.Dispatch.CarrierReference,
                    LineCount = x.Dispatch.Items.Count,
                    TotalQuantity = x.Dispatch.Items.Sum(i => i.QuantityDispatched),
                    DispatchedByName = MockUsers.NameOf(x.Dispatch.PostedBy ?? x.Dispatch.CreatedBy),
                })
                .ToList();
            return Task.FromResult(Page(rows, page, r => r.OrderByDescending(x => x.Date)));
        }
    }

    public Task<SalesDispatchDto> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        Require(Permissions.SalesOrdersView);
        lock (Store.Gate)
        {
            var d = Find(id);
            return Task.FromResult(ToDto(d, SoOf(d)));
        }
    }

    public Task<SalesDispatchDto> GetNewAsync(int salesOrderId, CancellationToken cancellationToken = default)
    {
        Require(Permissions.SalesDispatchesPost);
        lock (Store.Gate)
        {
            var so = FindSo(salesOrderId);
            so.EnsureCanDispatch();
            var template = new SalesDispatch { SalesOrderId = so.SalesOrderId, WarehouseId = so.WarehouseId, CreatedAt = Store.UtcNow, CreatedBy = Me };
            return Task.FromResult(ToDto(template, so));
        }
    }

    public Task<SalesDispatchDto> CreateAsync(SalesDispatchSaveRequest request, CancellationToken cancellationToken = default)
    {
        Require(Permissions.SalesDispatchesPost);
        lock (Store.Gate)
        {
            var so = FindSo(request.SalesOrderId);
            so.EnsureCanDispatch();
            var dispatch = new SalesDispatch
            {
                SalesDispatchId = Store.NextId(),
                DispatchNumber = Store.NextNumber("DSP"),
                SalesOrderId = so.SalesOrderId,
                WarehouseId = so.WarehouseId,
                CreatedAt = Store.UtcNow,
                CreatedBy = Me,
            };
            Apply(dispatch, so, request);
            Store.Dispatches.Add(dispatch);
            Store.Touch(dispatch);
            return Task.FromResult(ToDto(dispatch, so));
        }
    }

    public Task<SalesDispatchDto> UpdateAsync(int id, SalesDispatchSaveRequest request, CancellationToken cancellationToken = default)
    {
        Require(Permissions.SalesDispatchesPost);
        lock (Store.Gate)
        {
            var dispatch = Find(id);
            CheckVersion(dispatch, request.RowVersion);
            dispatch.EnsureEditable();
            if (request.SalesOrderId != 0 && request.SalesOrderId != dispatch.SalesOrderId)
                throw AppException.Validation("salesOrderId", "The sales order of a dispatch can't change.");
            var so = SoOf(dispatch);
            so.EnsureCanDispatch();
            Apply(dispatch, so, request);
            Store.Touch(dispatch, Me);
            return Task.FromResult(ToDto(dispatch, so));
        }
    }

    public Task DeleteAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        Require(Permissions.SalesDispatchesPost);
        lock (Store.Gate)
        {
            var dispatch = Find(id);
            CheckVersion(dispatch, rowVersion);
            PostedDocumentWorkflow.SalesDispatch.EnsureAllowed(dispatch.Status, DocumentActions.Delete);
            Store.Dispatches.Remove(dispatch);
        }
        return Task.CompletedTask;
    }

    public Task<SalesDispatchDto> PostAsync(int id, byte[] rowVersion, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        Require(Permissions.SalesDispatchesPost);
        lock (Store.Gate)
        {
            var dispatch = Find(id);
            var so = SoOf(dispatch);
            if (IsReplay(idempotencyKey, PostOperation, id)) return Task.FromResult(ToDto(dispatch, so));
            if (dispatch.Status != PostedDocumentStatus.Draft) throw AppException.AlreadyPosted(dispatch.DispatchNumber);
            CheckVersion(dispatch, rowVersion);
            so.EnsureCanDispatch();
            CheckQuantities(dispatch.Items.Select(i => (i.SalesOrderItemId, i.QuantityDispatched)).ToList(), so);
            var shortLines = dispatch.Items
                .Where(i => Store.OnHandOf(i.ProductId, dispatch.WarehouseId) < i.QuantityDispatched)
                .Select(i => new InsufficientStockLine(i.ProductId, Store.ProductInfo(i.ProductId).Sku, dispatch.WarehouseId, Store.WarehouseName(dispatch.WarehouseId),
                    Store.OnHandOf(i.ProductId, dispatch.WarehouseId), i.QuantityDispatched, i.SalesDispatchItemId))
                .ToList();
            if (shortLines.Count > 0) throw AppException.InsufficientStock(shortLines);
            var me = Me;
            foreach (var item in dispatch.Items)
            {
                item.UnitCost = Store.AverageCost(item.ProductId);
                Store.AddStock(item.ProductId, dispatch.WarehouseId, -item.QuantityDispatched);
            }
            dispatch.MarkPosted(me, Store.UtcNow);
            OrdersMockStore.ApplyDispatch(so, dispatch, +1);
            Store.DispatchPostings[dispatch.SalesDispatchId] = 95000 + dispatch.SalesDispatchId;
            Store.Touch(dispatch, me);
            Store.Touch(so, me);
            RememberKey(idempotencyKey, PostOperation, id);
            return Task.FromResult(ToDto(dispatch, so));
        }
    }

    public Task<SalesDispatchDto> ReverseAsync(int id, string reason, byte[] rowVersion, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        Require(Permissions.ReversalsPost);
        lock (Store.Gate)
        {
            var dispatch = Find(id);
            var so = SoOf(dispatch);
            if (IsReplay(idempotencyKey, ReverseOperation, id)) return Task.FromResult(ToDto(dispatch, so));
            CheckVersion(dispatch, rowVersion);
            PostedDocumentWorkflow.SalesDispatch.EnsureAllowed(dispatch.Status, DocumentActions.Reverse);
            so.EnsureCanReverseDispatch();
            var me = Me;
            dispatch.MarkReversed(me, Store.UtcNow, reason);
            foreach (var item in dispatch.Items) Store.AddStock(item.ProductId, dispatch.WarehouseId, item.QuantityDispatched);
            OrdersMockStore.ApplyDispatch(so, dispatch, -1);
            Store.Touch(dispatch, me);
            Store.Touch(so, me);
            RememberKey(idempotencyKey, ReverseOperation, id);
            return Task.FromResult(ToDto(dispatch, so));
        }
    }

    public async Task<byte[]> GetPdfAsync(int id, CancellationToken cancellationToken = default)
    {
        var dto = await GetAsync(id, cancellationToken);
        var a = dto.ShippingAddress;
        var lines = new List<string>
        {
            $"Sales order: {dto.SoNumber}",
            $"Customer: {dto.CustomerName}",
            $"Ship to: {string.Join(", ", new[] { a.AddressLine1, a.AddressLine2, a.City, a.Region, a.PostalCode, a.Country }.Where(x => !string.IsNullOrWhiteSpace(x)))}",
            $"From: {dto.WarehouseName}",
            $"Carrier reference: {dto.CarrierReference ?? "-"}",
            $"Status: {EnumDisplay.Label(dto.Status)}",
            "",
            "SKU         Product                              Quantity   Unit",
        };
        lines.AddRange(dto.Lines.Where(l => l.QuantityDispatched > 0).Select(l => $"{l.Sku,-10}  {l.ProductName,-34}  {Fmt.Qty(l.QuantityDispatched),9}   {l.UnitCode}"));
        lines.AddRange(["", "Received in good condition:  ____________________   Date: __________"]);
        return MockPdf.Build($"Delivery note {dto.DispatchNumber}", lines);
    }

    // ---------- helpers ----------

    private SalesDispatch Find(int id)
    {
        var d = Store.Dispatches.FirstOrDefault(x => x.SalesDispatchId == id) ?? throw AppException.NotFound();
        RequireScope(d.WarehouseId);
        return d;
    }

    private SalesOrder FindSo(int id)
    {
        var so = Store.SalesOrders.FirstOrDefault(s => s.SalesOrderId == id) ?? throw AppException.NotFound();
        RequireScope(so.WarehouseId);
        return so;
    }

    private SalesOrder SoOf(SalesDispatch d) => Store.SalesOrders.First(s => s.SalesOrderId == d.SalesOrderId);

    private void Apply(SalesDispatch dispatch, SalesOrder so, SalesDispatchSaveRequest r)
    {
        var errors = new List<FieldError>();
        MaxLength(errors, "carrierReference", r.CarrierReference, 100);
        MaxLength(errors, "notes", r.Notes, 1000);
        var lines = r.Lines.Where(l => l.Quantity != 0).ToList();
        if (lines.Count == 0) errors.Add(new(ErrorCodes.ValidationFailed, "lines", "Enter a quantity above 0 on at least one line."));
        foreach (var l in lines)
        {
            var item = so.Items.FirstOrDefault(i => i.SalesOrderItemId == l.SalesOrderLineId);
            if (item is null)
            {
                errors.Add(new(ErrorCodes.ValidationFailed, $"lines[{l.SalesOrderLineId}].quantity", "This line is not on the sales order."));
                continue;
            }
            ValidateQuantity(errors, $"lines[{l.SalesOrderLineId}].quantity", l.Quantity, Store.ProductInfo(item.ProductId).AllowsDecimal);
        }
        ThrowIfAny(errors);
        CheckQuantities(lines.Select(l => (l.SalesOrderLineId, l.Quantity)).ToList(), so);

        dispatch.CarrierReference = Clean(r.CarrierReference);
        dispatch.Notes = Clean(r.Notes);
        dispatch.Items = lines.Select(l =>
        {
            var item = so.Items.First(i => i.SalesOrderItemId == l.SalesOrderLineId);
            return new SalesDispatchItem
            {
                SalesDispatchItemId = Store.NextId(), SalesDispatchId = dispatch.SalesDispatchId, SalesOrderItemId = item.SalesOrderItemId,
                ProductId = item.ProductId, QuantityDispatched = l.Quantity,
            };
        }).ToList();
    }

    /// <summary>BR-SAL-05: dispatch quantity ≤ the line's remaining reservation (validation_failed under the line).</summary>
    private static void CheckQuantities(IReadOnlyList<(int SoLineId, decimal Quantity)> lines, SalesOrder so)
    {
        var errors = new List<FieldError>();
        foreach (var (lineId, qty) in lines)
        {
            var item = so.Items.First(i => i.SalesOrderItemId == lineId);
            if (qty > item.QuantityReserved)
                errors.Add(new(ErrorCodes.ValidationFailed, $"lines[{lineId}].quantity", $"At most {Fmt.Qty(item.QuantityReserved)} (reserved remaining)."));
        }
        ThrowIfAny(errors);
    }

    private SalesDispatchDto ToDto(SalesDispatch d, SalesOrder so)
    {
        var customer = Store.CustomerInfo(so.CustomerId);
        var canSeeCost = User.HasPermission(Permissions.ReversalsPost) || User.HasPermission(Permissions.SettingsManage);
        var mine = d.Items.ToDictionary(i => i.SalesOrderItemId);
        var soLines = so.Items.OrderBy(i => i.LineNumber)
            .Where(i => mine.ContainsKey(i.SalesOrderItemId) || (d.Status == PostedDocumentStatus.Draft && i.QuantityReserved > 0));
        var lines = soLines.Select(i =>
        {
            mine.TryGetValue(i.SalesOrderItemId, out var di);
            var p = Store.ProductInfo(i.ProductId);
            var posted = d.Status == PostedDocumentStatus.Posted && di is not null;
            return new SalesDispatchLineDto
            {
                SalesDispatchLineId = di?.SalesDispatchItemId ?? 0,
                SalesOrderLineId = i.SalesOrderItemId,
                ProductId = i.ProductId,
                Sku = p.Sku,
                ProductName = p.Name,
                UnitCode = p.Unit,
                AllowsDecimal = p.AllowsDecimal,
                QuantityOrdered = i.QuantityOrdered,
                QuantityDispatchedBefore = posted ? i.QuantityDispatched - di!.QuantityDispatched : i.QuantityDispatched,
                QuantityReservedRemaining = i.QuantityReserved,
                QuantityDispatched = di?.QuantityDispatched ?? 0,
                UnitCost = canSeeCost && d.Status != PostedDocumentStatus.Draft && di is not null ? di.UnitCost : null,
            };
        }).ToList();

        var actions = AllowedActions.For(PostedDocumentWorkflow.SalesDispatch, d.Status, User, User.CanAccessWarehouse(d.WarehouseId))
            .Add(DocumentActions.Edit, Permissions.SalesDispatchesPost, () => d.SalesDispatchId != 0)
            .Add(DocumentActions.Post, Permissions.SalesDispatchesPost, () => d.SalesDispatchId != 0 && SalesOrderWorkflow.Instance.IsAllowed(so.Status, DocumentActions.CreateDispatch))
            .Add(DocumentActions.Reverse, Permissions.ReversalsPost, () => SalesOrderWorkflow.Instance.IsAllowed(so.Status, DocumentActions.Reverse))
            .Add(DocumentActions.Delete, Permissions.SalesDispatchesPost, () => d.SalesDispatchId != 0)
            .AddExtra(OrderDocumentActions.Print, Permissions.SalesOrdersView, () => d.Status != PostedDocumentStatus.Draft)
            .Build();

        return new SalesDispatchDto
        {
            SalesDispatchId = d.SalesDispatchId,
            DispatchNumber = d.DispatchNumber,
            Status = d.Status,
            SalesOrderId = so.SalesOrderId,
            SoNumber = so.SoNumber,
            SalesOrderStatus = so.Status,
            CustomerId = so.CustomerId,
            CustomerName = customer.Name,
            WarehouseId = d.WarehouseId,
            WarehouseName = Store.WarehouseName(d.WarehouseId),
            ShippingAddress = MockSalesOrderService.AddressOf(so),
            CarrierReference = d.CarrierReference,
            Notes = d.Notes,
            CreatedAt = d.CreatedAt,
            CreatedByName = MockUsers.NameOf(d.CreatedBy),
            PostedAt = d.PostedAt,
            PostedByName = d.PostedBy is null ? null : MockUsers.NameOf(d.PostedBy),
            ReversedAt = d.ReversedAt,
            ReversedByName = d.ReversedBy is null ? null : MockUsers.NameOf(d.ReversedBy),
            ReverseReason = d.ReverseReason,
            StockPostingId = Store.DispatchPostings.TryGetValue(d.SalesDispatchId, out var posting) ? posting : null,
            Lines = lines,
            TotalQuantity = lines.Sum(l => l.QuantityDispatched),
            AllowedActions = actions,
            RowVersion = d.RowVersion,
        };
    }
}
