using StockFlow.Application.Common;
using StockFlow.Application.Lookups;
using StockFlow.Application.Security;
using StockFlow.Application.Transfers.Contracts;
using StockFlow.Domain.Common;
using StockFlow.Domain.Enums;
using StockFlow.Domain.Workflows;
using StockFlow.Web.Services;

namespace StockFlow.Web.Mocks.StockDocs;

/// <summary>
/// In-memory <see cref="IStockTransferService"/> (UI-R1). Imitates BR-TRF-01..08: source scope for requester and
/// dispatcher, destination scope for receiver, no self-approval, receiver cannot acknowledge the variance,
/// dispatch limited by requested and available, receive limited by dispatched with a reason for shortfalls.
/// </summary>
public sealed class MockStockTransferService(MockStockDocsStore store, ICurrentUser user, IBusinessClock clock) : IStockTransferService
{
    private static Workflow<TransferStatus> Flow => TransferWorkflow.Instance;

    public Task<PagedResult<TransferListItemDto>> ListAsync(TransferFilter filter, PageRequest page, CancellationToken cancellationToken = default)
    {
        Require(Permissions.InventoryView);
        lock (store.Sync)
        {
            IEnumerable<MockTransfer> q = store.Transfers.Where(Visible);
            q = filter.Tab switch
            {
                TransferListTab.AwaitingApproval => q.Where(t => t.Status == TransferStatus.Submitted
                    && user.HasPermission(Permissions.TransfersApprove) && !IsRequester(t)),
                TransferListTab.ToDispatch => q.Where(t => t.Status == TransferStatus.Approved
                    && user.HasPermission(Permissions.TransfersDispatch) && InScope(t.Source)),
                TransferListTab.InTransit => q.Where(t => t.Status == TransferStatus.InTransit
                    && user.HasPermission(Permissions.TransfersReceive) && InScope(t.Destination)),
                TransferListTab.VarianceReview => q.Where(t => t.Status == TransferStatus.VarianceReview),
                _ => q,
            };
            if (filter.SourceWarehouseId is { } src) q = q.Where(t => store.Warehouse(t.Source).Id == src);
            if (filter.DestinationWarehouseId is { } dst) q = q.Where(t => store.Warehouse(t.Destination).Id == dst);
            if (filter.Status is { } status) q = q.Where(t => t.Status == status);
            if (filter.From is { } from) q = q.Where(t => clock.ToBusinessDate(t.CreatedAt) >= from);
            if (filter.To is { } to) q = q.Where(t => clock.ToBusinessDate(t.CreatedAt) <= to);
            if (page.SearchTerm is { } term)
                q = q.Where(t => t.Number.Contains(term, StringComparison.OrdinalIgnoreCase)
                                 || (t.Notes?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
                                 || t.Lines.Any(l => store.Product(l.ProductId)?.Sku.Contains(term, StringComparison.OrdinalIgnoreCase) == true));

            var rows = q.Select(t => new TransferListItemDto(t.Id, t.Number, t.CreatedAt, store.Warehouse(t.Source).Id, store.Warehouse(t.Source).Name,
                store.Warehouse(t.Destination).Id, store.Warehouse(t.Destination).Name, t.Lines.Count, t.Status, t.CreatedBy.Name));
            rows = MockSort.Apply(rows, page.Sort, r => r.CreatedAt, new()
            {
                ["transfernumber"] = r => r.TransferNumber, ["number"] = r => r.TransferNumber, ["createdat"] = r => r.CreatedAt,
                ["sourcewarehousename"] = r => r.SourceWarehouseName, ["source"] = r => r.SourceWarehouseName,
                ["destinationwarehousename"] = r => r.DestinationWarehouseName, ["destination"] = r => r.DestinationWarehouseName,
                ["linecount"] = r => r.LineCount, ["status"] = r => r.Status, ["requestedbyname"] = r => r.RequestedByName,
            });
            var list = rows.ToList();
            return Task.FromResult(new PagedResult<TransferListItemDto>(
                list.Skip(page.Skip).Take(page.SafePageSize).ToList(), page.SafePage, page.SafePageSize, list.Count));
        }
    }

    public Task<TransferDto> GetAsync(int id, CancellationToken cancellationToken = default)
    {
        Require(Permissions.InventoryView);
        lock (store.Sync) return Task.FromResult(ToDto(Find(id)));
    }

    public Task<IReadOnlyList<WarehouseRefDto>> GetDestinationWarehousesAsync(CancellationToken cancellationToken = default)
    {
        Require(Permissions.TransfersCreate);
        IReadOnlyList<WarehouseRefDto> list = store.Warehouses.OrderBy(w => w.Name).Select(w => new WarehouseRefDto(w.Id, w.Code, w.Name)).ToList();
        return Task.FromResult(list);
    }

    public Task<IReadOnlyList<TransferProductOptionDto>> SearchProductsAsync(int sourceWarehouseId, string? term, int take = 20, CancellationToken cancellationToken = default)
    {
        Require(Permissions.TransfersCreate);
        lock (store.Sync)
        {
            var wh = WarehouseInScope(sourceWarehouseId, "sourceWarehouseId");
            var t = term?.Trim();
            IReadOnlyList<TransferProductOptionDto> items = store.Products
                .Where(p => string.IsNullOrEmpty(t) || p.Sku.Contains(t, StringComparison.OrdinalIgnoreCase) || p.Name.Contains(t, StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p.Sku).Take(Math.Clamp(take, 1, 50))
                .Select(p => new TransferProductOptionDto(p.Id, p.Sku, p.Name, p.Unit, p.AllowsDecimal, store.OnHand(wh.Code, p.Id), store.Available(wh.Code, p.Id)))
                .ToList();
            return Task.FromResult(items);
        }
    }

    public Task<TransferDto> CreateAsync(TransferSaveRequest request, CancellationToken cancellationToken = default)
    {
        Require(Permissions.TransfersCreate);
        lock (store.Sync)
        {
            var (src, dst) = Validate(request);
            var t = new MockTransfer
            {
                Id = store.Transfers.Select(x => x.Id).DefaultIfEmpty(0).Max() + 1,
                Number = store.NextNumber("TRF", store.Transfers.Select(x => x.Number), clock.Today.Year),
                Source = src.Code, Destination = dst.Code, Notes = Clean(request.Notes), CreatedAt = clock.UtcNow, CreatedBy = Me(),
                Lines = request.Lines.Select(l => new MockTransferLine { Id = store.NextLineId(), ProductId = l.ProductId, QuantityRequested = l.QuantityRequested }).ToList(),
            };
            store.Transfers.Add(t);
            return Task.FromResult(ToDto(t));
        }
    }

    public Task<TransferDto> UpdateAsync(int id, TransferSaveRequest request, CancellationToken cancellationToken = default)
    {
        Require(Permissions.TransfersCreate);
        lock (store.Sync)
        {
            var t = Find(id);
            Flow.EnsureAllowed(t.Status, DocumentActions.Edit);
            RequireSourceScope(t);
            t.EnsureVersion(request.RowVersion);
            var (src, dst) = Validate(request);
            t.Source = src.Code;
            t.Destination = dst.Code;
            t.Notes = Clean(request.Notes);
            t.Lines = request.Lines.Select(l => new MockTransferLine { Id = store.NextLineId(), ProductId = l.ProductId, QuantityRequested = l.QuantityRequested }).ToList();
            t.Touch();
            return Task.FromResult(ToDto(t));
        }
    }

    public Task DeleteAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        Require(Permissions.TransfersCreate);
        lock (store.Sync)
        {
            var t = Find(id);
            Flow.EnsureAllowed(t.Status, DocumentActions.Delete);
            RequireSourceScope(t);
            if (!IsMe(t.CreatedBy) || t.SubmittedAt is not null) throw AppException.Forbidden();
            t.EnsureVersion(rowVersion);
            store.Transfers.Remove(t);
        }
        return Task.CompletedTask;
    }

    public Task<TransferDto> SubmitAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        Require(Permissions.TransfersCreate);
        lock (store.Sync)
        {
            var t = Find(id);
            Flow.EnsureAllowed(t.Status, DocumentActions.Submit);
            RequireSourceScope(t);
            t.EnsureVersion(rowVersion);
            if (t.Lines.Count == 0) throw AppException.Validation("lines", "Add at least one line.");
            t.SubmittedAt = clock.UtcNow;
            t.SubmittedBy = Me();
            t.RejectedReason = null;
            t.RejectedBy = null;
            t.RejectedAt = null;
            t.Status = TransferStatus.Submitted;
            t.Touch();
            return Task.FromResult(ToDto(t));
        }
    }

    public Task<TransferDto> ApproveAsync(int id, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        Require(Permissions.TransfersApprove);
        lock (store.Sync)
        {
            var t = Find(id);
            Flow.EnsureAllowed(t.Status, DocumentActions.Approve);
            if (IsRequester(t)) throw DomainException.SelfApproval(Flow.DocumentType);
            t.EnsureVersion(rowVersion);
            t.ApprovedAt = clock.UtcNow;
            t.ApprovedBy = Me();
            t.Status = TransferStatus.Approved;
            t.Touch();
            return Task.FromResult(ToDto(t));
        }
    }

    public Task<TransferDto> RejectAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        Require(Permissions.TransfersApprove);
        lock (store.Sync)
        {
            var t = Find(id);
            Flow.EnsureAllowed(t.Status, DocumentActions.Reject);
            if (IsRequester(t)) throw DomainException.SelfApproval(Flow.DocumentType);
            t.EnsureVersion(rowVersion);
            t.RejectedReason = RequireReason(reason);
            t.RejectedBy = Me();
            t.RejectedAt = clock.UtcNow;
            t.Status = TransferStatus.Draft;
            t.Touch();
            return Task.FromResult(ToDto(t));
        }
    }

    public Task<TransferDto> DispatchAsync(int id, TransferDispatchRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        Require(Permissions.TransfersDispatch);
        lock (store.Sync)
        {
            if (store.TryReplay<TransferDto>(idempotencyKey, "transfer.dispatch", Me().Email, new { id, request.Lines, request.RowVersion }, out var replay)) return Task.FromResult(replay!);
            var t = Find(id);
            Flow.EnsureAllowed(t.Status, DocumentActions.Dispatch);
            if (!InScope(t.Source)) throw AppException.NotFound();
            t.EnsureVersion(request.RowVersion);

            var errors = new List<FieldError>();
            var shortages = new List<InsufficientStockLine>();
            var quantities = new Dictionary<int, decimal>();
            foreach (var line in t.Lines)
            {
                var qty = request.Lines.FirstOrDefault(l => l.StockTransferItemId == line.Id)?.QuantityDispatched ?? 0;
                var p = store.Product(line.ProductId)!;
                var field = $"lines[{line.Id}].quantityDispatched";
                if (qty < 0) errors.Add(new FieldError(ErrorCodes.ValidationFailed, field, "No negative quantities."));
                else if (qty > line.QuantityRequested) errors.Add(new FieldError(ErrorCodes.ValidationFailed, field, $"At most the requested {Fmt.Qty(line.QuantityRequested)}."));
                else if (!p.AllowsDecimal && decimal.Truncate(qty) != qty) errors.Add(new FieldError(ErrorCodes.ValidationFailed, field, $"Whole numbers only for {p.Unit}."));
                else if (qty > store.Available(t.Source, p.Id))
                {
                    var wh = store.Warehouse(t.Source);
                    shortages.Add(new InsufficientStockLine(p.Id, p.Sku, wh.Id, wh.Name, store.Available(t.Source, p.Id), qty, line.Id));
                }
                quantities[line.Id] = qty;
            }
            if (errors.Count == 0 && quantities.Values.All(q => q == 0))
                errors.Add(new FieldError(ErrorCodes.ValidationFailed, "lines", "Dispatch at least one line."));
            if (errors.Count > 0) throw AppException.Validation(errors);
            if (shortages.Count > 0) throw AppException.InsufficientStock(shortages);

            foreach (var line in t.Lines)
            {
                line.QuantityDispatched = quantities[line.Id];
                line.UnitCost = store.Product(line.ProductId)!.AverageCost ?? 0;
                if (line.QuantityDispatched > 0)
                {
                    var b = store.Balance(t.Source, line.ProductId);
                    b.OnHand -= line.QuantityDispatched;
                    b.HasTransactions = true;
                }
            }
            t.DispatchedAt = clock.UtcNow;
            t.DispatchedBy = Me();
            t.Status = TransferStatus.InTransit;
            t.Touch();
            var dto = ToDto(t);
            store.SaveReplay(idempotencyKey, "transfer.dispatch", Me().Email, new { id, request.Lines, request.RowVersion }, dto);
            return Task.FromResult(dto);
        }
    }

    public Task<TransferDto> ReceiveAsync(int id, TransferReceiveRequest request, Guid idempotencyKey, CancellationToken cancellationToken = default)
    {
        Require(Permissions.TransfersReceive);
        lock (store.Sync)
        {
            if (store.TryReplay<TransferDto>(idempotencyKey, "transfer.receive", Me().Email, new { id, request.Lines, request.RowVersion }, out var replay)) return Task.FromResult(replay!);
            var t = Find(id);
            Flow.EnsureAllowed(t.Status, DocumentActions.Receive);
            if (!InScope(t.Destination)) throw AppException.NotFound();
            t.EnsureVersion(request.RowVersion);

            var errors = new List<FieldError>();
            var received = new Dictionary<int, (decimal Qty, string? Reason)>();
            foreach (var line in t.Lines)
            {
                var input = request.Lines.FirstOrDefault(l => l.StockTransferItemId == line.Id);
                var qty = input?.QuantityReceived ?? 0;
                var p = store.Product(line.ProductId)!;
                var field = $"lines[{line.Id}].quantityReceived";
                if (qty < 0) errors.Add(new FieldError(ErrorCodes.ValidationFailed, field, "No negative quantities."));
                else if (qty > line.QuantityDispatched) errors.Add(new FieldError(ErrorCodes.ValidationFailed, field, $"At most the dispatched {Fmt.Qty(line.QuantityDispatched)}."));
                else if (!p.AllowsDecimal && decimal.Truncate(qty) != qty) errors.Add(new FieldError(ErrorCodes.ValidationFailed, field, $"Whole numbers only for {p.Unit}."));
                var reason = string.IsNullOrWhiteSpace(input?.VarianceReason) ? null : input!.VarianceReason!.Trim();
                if (qty < line.QuantityDispatched && reason is null)
                    errors.Add(new FieldError(ErrorCodes.ValidationFailed, $"lines[{line.Id}].varianceReason", "A reason is required for the shortfall."));
                if (reason?.Length > 500) errors.Add(new FieldError(ErrorCodes.ValidationFailed, $"lines[{line.Id}].varianceReason", "At most 500 characters."));
                received[line.Id] = (qty, qty < line.QuantityDispatched ? reason : null);
            }
            if (errors.Count > 0) throw AppException.Validation(errors);

            foreach (var line in t.Lines)
            {
                var (qty, reason) = received[line.Id];
                line.QuantityReceived = qty;
                line.VarianceReason = reason;
                if (qty > 0)
                {
                    var b = store.Balance(t.Destination, line.ProductId);
                    b.OnHand += qty;
                    b.HasTransactions = true;
                }
            }
            t.ReceivedAt = clock.UtcNow;
            t.ReceivedBy = Me();
            t.Status = t.Lines.All(l => l.QuantityReceived >= l.QuantityDispatched) ? TransferStatus.Received : TransferStatus.VarianceReview;
            t.Touch();
            var dto = ToDto(t);
            store.SaveReplay(idempotencyKey, "transfer.receive", Me().Email, new { id, request.Lines, request.RowVersion }, dto);
            return Task.FromResult(dto);
        }
    }

    public Task<TransferDto> AcknowledgeVarianceAsync(int id, string? comment, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        Require(Permissions.TransfersApprove);
        lock (store.Sync)
        {
            var t = Find(id);
            Flow.EnsureAllowed(t.Status, DocumentActions.AcknowledgeVariance);
            if (IsMe(t.ReceivedBy)) throw DomainException.SelfApproval(Flow.DocumentType);
            t.EnsureVersion(rowVersion);
            t.VarianceAcknowledgedAt = clock.UtcNow;
            t.VarianceAcknowledgedBy = Me();
            t.Status = TransferStatus.Received;
            t.Touch();
            return Task.FromResult(ToDto(t));
        }
    }

    public Task<TransferDto> CancelAsync(int id, string reason, byte[] rowVersion, CancellationToken cancellationToken = default)
    {
        Require(Permissions.TransfersCreate);
        lock (store.Sync)
        {
            var t = Find(id);
            Flow.EnsureAllowed(t.Status, DocumentActions.Cancel);
            RequireSourceScope(t);
            t.EnsureVersion(rowVersion);
            t.CancelReason = RequireReason(reason);
            t.CancelledAt = clock.UtcNow;
            t.CancelledBy = Me();
            t.Status = TransferStatus.Cancelled;
            t.Touch();
            return Task.FromResult(ToDto(t));
        }
    }

    public Task<TransferNoteFile> GetTransferNotePdfAsync(int id, CancellationToken cancellationToken = default)
    {
        Require(Permissions.InventoryView);
        lock (store.Sync)
        {
            var t = Find(id);
            if (!CanPrint(t)) throw DomainException.InvalidTransition(Flow.DocumentType, TransferActions.Print, EnumDisplay.Label(t.Status));
            var lines = new List<string>
            {
                $"Transfer note {t.Number}",
                "",
                $"From: {store.Warehouse(t.Source).Name}",
                $"To: {store.Warehouse(t.Destination).Name}",
                $"Status: {EnumDisplay.Label(t.Status)}",
                $"Requested: {Fmt.Date(t.CreatedAt, clock)} by {t.CreatedBy.Name}",
            };
            if (t.ApprovedAt is not null) lines.Add($"Approved: {Fmt.Date(t.ApprovedAt, clock)} by {t.ApprovedBy?.Name}");
            if (t.DispatchedAt is not null) lines.Add($"Dispatched: {Fmt.Date(t.DispatchedAt, clock)} by {t.DispatchedBy?.Name}");
            if (t.ReceivedAt is not null) lines.Add($"Received: {Fmt.Date(t.ReceivedAt, clock)} by {t.ReceivedBy?.Name}");
            lines.Add("");
            lines.Add("SKU        Product                         Unit   Requested  Dispatched  Received");
            foreach (var l in t.Lines)
            {
                var p = store.Product(l.ProductId)!;
                lines.Add($"{p.Sku,-10} {Truncate(p.Name, 30),-31} {p.Unit,-6} {Fmt.Qty(l.QuantityRequested),9}  {Fmt.Qty(l.QuantityDispatched),10}  {Fmt.Qty(l.QuantityReceived),8}");
            }
            if (!string.IsNullOrWhiteSpace(t.Notes)) { lines.Add(""); lines.Add($"Notes: {t.Notes}"); }
            lines.Add("");
            lines.Add("Dispatched by: ____________________    Received by: ____________________");
            return Task.FromResult(new TransferNoteFile($"{t.Number}.pdf", "application/pdf", MockPdf.FromLines(lines)));
        }
    }

    // ---------------------------------------------------------------- helpers

    private (MockWarehouse Source, MockWarehouse Destination) Validate(TransferSaveRequest request)
    {
        var errors = new List<FieldError>();
        void Add(string field, string detail) => errors.Add(new FieldError(ErrorCodes.ValidationFailed, field, detail));
        MockWarehouse? src = null, dst = null;
        if (request.SourceWarehouseId == 0) Add("sourceWarehouseId", "Choose the source warehouse.");
        else src = WarehouseInScope(request.SourceWarehouseId, "sourceWarehouseId");
        if (request.DestinationWarehouseId == 0) Add("destinationWarehouseId", "Choose the destination warehouse.");
        else if ((dst = store.WarehouseById(request.DestinationWarehouseId)) is null) Add("destinationWarehouseId", "Choose an active warehouse.");
        if (src is not null && dst is not null && src.Id == dst.Id) Add("destinationWarehouseId", "Destination must differ from the source warehouse.");
        if (request.Notes?.Length > 1000) Add("notes", "At most 1000 characters.");
        if (request.Lines.Count == 0) Add("lines", "Add at least one line.");
        var seen = new HashSet<int>();
        for (var i = 0; i < request.Lines.Count; i++)
        {
            var l = request.Lines[i];
            var p = store.Product(l.ProductId);
            if (p is null) { Add($"lines[{i}].productId", "Choose a product."); continue; }
            if (!seen.Add(p.Id)) Add($"lines[{i}].productId", $"{p.Sku} is already on this transfer.");
            if (l.QuantityRequested <= 0) Add($"lines[{i}].quantityRequested", "Must be greater than 0.");
            else if (decimal.Round(l.QuantityRequested, 4) != l.QuantityRequested) Add($"lines[{i}].quantityRequested", "At most 4 decimals.");
            else if (!p.AllowsDecimal && decimal.Truncate(l.QuantityRequested) != l.QuantityRequested) Add($"lines[{i}].quantityRequested", $"Whole numbers only for {p.Unit}.");
        }
        if (errors.Count > 0) throw AppException.Validation(errors);
        return (src!, dst!);
    }

    private TransferDto ToDto(MockTransfer t)
    {
        var src = store.Warehouse(t.Source);
        var dst = store.Warehouse(t.Destination);
        var beforeDispatch = t.Status is TransferStatus.Draft or TransferStatus.Submitted or TransferStatus.Approved;
        var showSource = user.HasPermission(Permissions.InventoryView) && InScope(t.Source);
        var dispatched = t.DispatchedAt is not null;
        var received = t.ReceivedAt is not null;
        var lines = t.Lines.Select(l =>
        {
            var p = store.Product(l.ProductId)!;
            return new TransferLineDto
            {
                StockTransferItemId = l.Id, ProductId = p.Id, Sku = p.Sku, ProductName = p.Name, UnitCode = p.Unit, AllowsDecimal = p.AllowsDecimal,
                QuantityRequested = l.QuantityRequested, QuantityDispatched = l.QuantityDispatched, QuantityReceived = l.QuantityReceived,
                QuantityDropped = dispatched ? l.QuantityRequested - l.QuantityDispatched : 0,
                Variance = received ? l.QuantityDispatched - l.QuantityReceived : 0,
                VarianceReason = l.VarianceReason, UnitCost = l.UnitCost,
                AvailableAtSource = beforeDispatch && showSource ? store.Available(t.Source, p.Id) : null,
            };
        }).ToList();
        var isDraft = t.Status == TransferStatus.Draft;
        return new TransferDto
        {
            StockTransferId = t.Id, TransferNumber = t.Number, Source = new WarehouseRefDto(src.Id, src.Code, src.Name),
            Destination = new WarehouseRefDto(dst.Id, dst.Code, dst.Name), Status = t.Status, Notes = t.Notes,
            CreatedAt = t.CreatedAt, RequestedByName = t.CreatedBy.Name, SubmittedAt = t.SubmittedAt, SubmittedByName = t.SubmittedBy?.Name,
            ApprovedAt = t.ApprovedAt, ApprovedByName = t.ApprovedBy?.Name, DispatchedAt = t.DispatchedAt, DispatchedByName = t.DispatchedBy?.Name,
            ReceivedAt = t.ReceivedAt, ReceivedByName = t.ReceivedBy?.Name, VarianceAcknowledgedAt = t.VarianceAcknowledgedAt,
            VarianceAcknowledgedByName = t.VarianceAcknowledgedBy?.Name, CancelledAt = t.CancelledAt, CancelledByName = t.CancelledBy?.Name,
            CancelReason = t.CancelReason, RejectedReason = isDraft ? t.RejectedReason : null, RejectedByName = isDraft ? t.RejectedBy?.Name : null,
            RejectedAt = isDraft ? t.RejectedAt : null, Lines = lines, HasVariance = lines.Any(l => l.Variance > 0),
            AllowedActions = Actions(t), RowVersion = t.RowVersion,
        };
    }

    private IReadOnlyList<string> Actions(MockTransfer t)
    {
        var source = InScope(t.Source);
        var destination = InScope(t.Destination);
        return AllowedActions.For(Flow, t.Status, user, source || destination)
            .Add(DocumentActions.Edit, Permissions.TransfersCreate, inScopeOverride: source)
            .Add(DocumentActions.Submit, Permissions.TransfersCreate, inScopeOverride: source)
            .Add(DocumentActions.Approve, Permissions.TransfersApprove, () => !IsRequester(t))
            .Add(DocumentActions.Reject, Permissions.TransfersApprove, () => !IsRequester(t))
            .Add(DocumentActions.Dispatch, Permissions.TransfersDispatch, inScopeOverride: source)
            .Add(DocumentActions.Receive, Permissions.TransfersReceive, inScopeOverride: destination)
            .Add(DocumentActions.AcknowledgeVariance, Permissions.TransfersApprove, () => !IsMe(t.ReceivedBy))
            .Add(DocumentActions.Cancel, Permissions.TransfersCreate, inScopeOverride: source)
            .Add(DocumentActions.Delete, Permissions.TransfersCreate, () => IsMe(t.CreatedBy) && t.SubmittedAt is null, inScopeOverride: source)
            .AddExtra(TransferActions.Print, Permissions.InventoryView, () => CanPrint(t))
            .Build();
    }

    private static bool CanPrint(MockTransfer t) =>
        t.Status is TransferStatus.Approved or TransferStatus.InTransit or TransferStatus.VarianceReview or TransferStatus.Received;

    private MockTransfer Find(int id)
    {
        var t = store.Transfers.FirstOrDefault(x => x.Id == id) ?? throw AppException.NotFound();
        if (!Visible(t)) throw AppException.NotFound();
        return t;
    }

    private bool Visible(MockTransfer t) => InScope(t.Source) || InScope(t.Destination);

    private bool InScope(string code) => user.CanAccessWarehouse(store.Warehouse(code).Id);

    private void RequireSourceScope(MockTransfer t)
    {
        if (!InScope(t.Source)) throw AppException.NotFound();
    }

    private MockWarehouse WarehouseInScope(int warehouseId, string field)
    {
        var wh = store.WarehouseById(warehouseId) ?? throw AppException.Validation(field, "Choose an active warehouse.");
        if (!user.CanAccessWarehouse(wh.Id)) throw AppException.NotFound();
        return wh;
    }

    private void Require(string permission)
    {
        if (!user.IsAuthenticated) throw AppException.Unauthenticated();
        if (!user.HasPermission(permission)) throw AppException.Forbidden(permission);
    }

    private static string RequireReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw AppException.Validation("reason", "A reason is required.");
        if (reason.Length > 500) throw AppException.Validation("reason", "At most 500 characters.");
        return reason.Trim();
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 3)] + "...";

    private MockUser Me() => new(user.UserName ?? "", user.FullName ?? user.UserName ?? "");

    private bool IsMe(MockUser? u) => u is not null && string.Equals(u.Email, user.UserName, StringComparison.OrdinalIgnoreCase);

    private bool IsRequester(MockTransfer t) => IsMe(t.CreatedBy) || IsMe(t.SubmittedBy);
}
